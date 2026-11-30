// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas;
using TeXSync.Interop;
using TeXSync.Core.Services;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace TeXSync.App.Services.Pdf;

internal sealed class PdfDoubleBufferedDocumentService
{
    private long version;

    internal async Task<Snapshot> OpenAsync(byte[] pdf, Task<DocumentSession.SyncTexSnapshot?> syncTask)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(pdf);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var document = await PdfDocument.LoadFromStreamAsync(stream);
            var sizes = new PdfPageSize[document.PageCount];
            for (var i = 0u; i < document.PageCount; i++)
            {
                using var page = document.GetPage(i);
                sizes[i] = new(page.Size.Width, page.Size.Height);
            }
            return new Snapshot(++version, document, stream, sizes, await syncTask);
        }
        catch
        {
            stream.Dispose();
            (await syncTask)?.Dispose();
            throw;
        }
    }

    internal sealed class Snapshot(long version, PdfDocument document, InMemoryRandomAccessStream stream,
        IReadOnlyList<PdfPageSize> sizes, DocumentSession.SyncTexSnapshot? sync) : IDisposable
    {
        private const int CacheCapacity = 14;
        private const long PixelLimit = 64 * 1024 * 1024;
        private readonly Dictionary<(long Version, int Page, uint DpiBucket), CanvasBitmap> images = [];
        private readonly LinkedList<(long Version, int Page, uint DpiBucket)> lru = [];
        private readonly Dictionary<(long Version, int Page, uint DpiBucket), Task> inFlight = [];
        private long pixels;
        private bool disposed;

        internal PdfDocument Document => document;
        internal IReadOnlyList<PdfPageSize> Sizes => sizes;
        internal DocumentSession.SyncTexSnapshot? Sync => disposed ? null : sync;

        internal CanvasBitmap? Get(int page, uint bucket)
        {
            if (disposed) return null;
            var key = (version, page, bucket);
            if (images.TryGetValue(key, out var bitmap))
            {
                lru.Remove(key);
                lru.AddFirst(key);
                return bitmap;
            }
            // Keep a previous DPI raster visible while the new bucket is rendered.
            foreach (var item in lru)
            {
                if (item.Page == page) return images[item];
            }
            return null;
        }

        internal bool HasPage(int page, uint bucket) => !disposed && images.ContainsKey((version, page, bucket));

        internal Task EnsurePageAsync(int page, uint bucket)
        {
            var key = (version, page, bucket);
            if (disposed || images.ContainsKey(key)) return Task.CompletedTask;
            if (inFlight.TryGetValue(key, out var existing)) return existing;
            var task = RenderAsync();
            if (!task.IsCompleted)
            {
                inFlight.Add(key, task);
            }
            return task;

            async Task RenderAsync()
            {
                try
                {
                    using var sheet = document.GetPage((uint)page);
                    using var raster = new InMemoryRandomAccessStream();
                    await sheet.RenderToStreamAsync(raster, new PdfPageRenderOptions { DestinationWidth = bucket });
                    raster.Seek(0);
                    var image = await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), raster);
                    if (disposed)
                    {
                        image.Dispose();
                        return;
                    }
                    images.Add(key, image);
                    lru.AddFirst(key);
                    pixels += ImagePixels(image);
                    while (lru.Count > CacheCapacity || pixels > PixelLimit)
                    {
                        var oldest = lru.Last!.Value;
                        lru.RemoveLast();
                        var evicted = images[oldest];
                        images.Remove(oldest);
                        pixels -= ImagePixels(evicted);
                        evicted.Dispose();
                    }
                }
                finally
                {
                    inFlight.Remove(key);
                    if (disposed && inFlight.Count == 0) stream.Dispose();
                }
            }
        }

        private static long ImagePixels(CanvasBitmap image) => (long)image.SizeInPixels.Width * image.SizeInPixels.Height;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            sync?.Dispose();
            foreach (var image in images.Values) image.Dispose();
            images.Clear();
            lru.Clear();
            if (inFlight.Count == 0) stream.Dispose();
        }
    }
}
