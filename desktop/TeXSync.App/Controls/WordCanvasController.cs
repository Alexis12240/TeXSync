// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace TeXSync.App.Controls;

internal sealed class WordCanvasController : Grid
{
    private readonly CanvasControl canvas = new() { ClearColor = Microsoft.UI.Colors.Transparent };
    private readonly AcademicElement.Figure figure;
    private readonly double availableWidth;
    private CanvasBitmap? raster;
    private bool unloaded;
    private bool selected;
    private bool cropMode;
    private uint? pointerId;
    private Point origin;
    private Point pointer;
    private UIElement? dragSpace;
    private readonly CompositeTransform transform = new();
    private WordCrop? pendingCrop;
    private DragAction gesture;
    private (int X, int Y) edges;
    private const double Handle = 8;
    private static readonly Color FocusColor = Color.FromArgb(255, 31, 107, 214);
    private enum DragAction { None, Move, Resize, Crop }

    internal WordCanvasController(AcademicElement.Figure figure, double availableWidth)
    {
        this.figure = figure;
        this.availableWidth = availableWidth;
        Width = availableWidth * figure.Visual.WidthPercent / 100;
        Height = Math.Min(Width * .6, 300);
        HorizontalAlignment = figure.Alignment switch
        {
            FigurePosition.Left => HorizontalAlignment.Left, FigurePosition.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        };
        RenderTransformOrigin = new Point(.5, .5);
        transform.Rotation = figure.Visual.Rotation;
        RenderTransform = transform;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(canvas,
            string.IsNullOrWhiteSpace(figure.Caption) ? "Imagen de Word" : figure.Caption);
        Children.Add(canvas);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        canvas.CreateResources += (_, _) => _ = LoadAsync();
        canvas.Draw += Draw;
        canvas.PointerPressed += Pressed;
        canvas.PointerMoved += Moved;
        canvas.PointerReleased += Released;
        canvas.PointerCaptureLost += (_, _) => Cancel();
        canvas.PointerCanceled += (_, _) => Cancel();
        Unloaded += (_, _) =>
        {
            unloaded = true;
            raster?.Dispose();
            raster = null;
            canvas.RemoveFromVisualTree();
        };
    }

    internal event Action<bool>? SelectRequested;
    internal event Action<WordCrop?>? CropCommitted;
    internal event Action<double, double>? MoveCommitted;
    internal event Action<byte>? WidthCommitted;
    internal event Action<string>? LoadFailed;
    internal int Asset { get; init; }

    internal void Present(bool isSelected, bool cropping)
    {
        selected = isSelected;
        var nextCropMode = cropping && selected;
        if (cropMode != nextCropMode)
        {
            cropMode = nextCropMode;
            SetHeight();
        }
        canvas.Invalidate();
    }

    private async Task LoadAsync()
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(figure.Image);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = await CanvasBitmap.LoadAsync(canvas.Device, stream);
            if (unloaded) { bitmap.Dispose(); return; }
            raster?.Dispose();
            raster = bitmap;
            SetHeight();
            canvas.Invalidate();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!unloaded) LoadFailed?.Invoke(error.Message);
        }
    }

    private void SetHeight()
    {
        if (raster is not { } bitmap) return;
        var region = cropMode ? bitmap.Bounds : CropSource(bitmap, figure.Visual.Crop);
        Height = Math.Max(1, Width * region.Height / Math.Max(1, region.Width));
    }

    private void Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (raster is not { } bitmap) return;
        var drawing = args.DrawingSession;
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        var source = cropMode ? bitmap.Bounds : CropSource(bitmap, figure.Visual.Crop);
        if (gesture is DragAction.Move && pointerId is not null)
        {
            var delta = Delta();
            if (Math.Abs(delta.X) < 1)
                drawing.DrawLine((float)(ActualWidth / 2), 0, (float)(ActualWidth / 2), (float)ActualHeight, FocusColor, 1);
        }
        if (gesture == DragAction.Resize && pointerId is not null)
        {
            var width = Math.Clamp(ActualWidth + Delta().X, availableWidth * .05, availableWidth);
            drawing.DrawRectangle(0, 0, (float)Math.Min(width, ActualWidth), (float)(ActualHeight * width / ActualWidth), FocusColor, 1);
        }
        drawing.DrawImage(bitmap, area, source);
        if (!cropMode && figure.Visual.Frame > 0)
        {
            var ink = Color.FromArgb(255, 34, 54, 82);
            drawing.DrawRectangle(1, 1, Math.Max(0, (float)ActualWidth - 2), Math.Max(0, (float)ActualHeight - 2), ink, 2);
            if (figure.Visual.Frame == 2 && ActualWidth > 10 && ActualHeight > 10)
                drawing.DrawRectangle(5, 5, (float)ActualWidth - 10, (float)ActualHeight - 10, ink, 1);
        }
        if (!selected) return;
        if (cropMode)
        {
            var retained = CropSource(bitmap, pendingCrop ?? figure.Visual.Crop);
            var frame = new Rect(retained.X / bitmap.Bounds.Width * ActualWidth, retained.Y / bitmap.Bounds.Height * ActualHeight,
                retained.Width / bitmap.Bounds.Width * ActualWidth, retained.Height / bitmap.Bounds.Height * ActualHeight);
            var shade = Color.FromArgb(105, 0, 0, 0);
            drawing.FillRectangle(new Rect(0, 0, ActualWidth, frame.Top), shade);
            drawing.FillRectangle(new Rect(0, frame.Bottom, ActualWidth, Math.Max(0, ActualHeight - frame.Bottom)), shade);
            drawing.FillRectangle(new Rect(0, frame.Top, frame.Left, frame.Height), shade);
            drawing.FillRectangle(new Rect(frame.Right, frame.Top, Math.Max(0, ActualWidth - frame.Right), frame.Height), shade);
            drawing.DrawRectangle(frame, Color.FromArgb(255, 0, 0, 0), 1.5f);
            foreach (var x in new[] { frame.Left, frame.Left + frame.Width / 2, frame.Right })
                foreach (var y in new[] { frame.Top, frame.Top + frame.Height / 2, frame.Bottom })
                    if (x != frame.Left + frame.Width / 2 || y != frame.Top + frame.Height / 2)
                        Grip(x, y, Color.FromArgb(255, 0, 0, 0));
        }
        else
        {
            drawing.DrawRectangle(0, 0, (float)Math.Max(0, ActualWidth - 1), (float)Math.Max(0, ActualHeight - 1), FocusColor, 1);
            Grip(ActualWidth - Handle / 2, ActualHeight - Handle / 2, FocusColor);
        }

        void Grip(double x, double y, Color color) => drawing.FillRectangle(
            (float)Math.Clamp(x - Handle / 2, 0, Math.Max(0, ActualWidth - Handle)),
            (float)Math.Clamp(y - Handle / 2, 0, Math.Max(0, ActualHeight - Handle)),
            (float)Handle, (float)Handle, color);
    }

    private void Pressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(canvas);
        if (!point.Properties.IsLeftButtonPressed || raster is null || !canvas.CapturePointer(args.Pointer)) return;
        var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        SelectRequested?.Invoke(control || args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control));
        if (!selected)
        {
            canvas.ReleasePointerCapture(args.Pointer);
            return;
        }
        pointerId = args.Pointer.PointerId;
        origin = pointer = point.Position;
        pendingCrop = null;
        if (cropMode)
        {
            gesture = DragAction.Crop;
            var rect = CropSource(raster, figure.Visual.Crop);
            var x = point.Position.X / ActualWidth * raster.Bounds.Width;
            var y = point.Position.Y / ActualHeight * raster.Bounds.Height;
            edges = (Edge(x, rect.Left, rect.Right, raster.Bounds.Width * Handle / ActualWidth),
                Edge(y, rect.Top, rect.Bottom, raster.Bounds.Height * Handle / ActualHeight));
            if (edges == (0, 0))
            {
                Cancel();
                canvas.ReleasePointerCapture(args.Pointer);
            }
        }
        else
        {
            gesture = point.Position.X >= ActualWidth - 16 && point.Position.Y >= ActualHeight - 16
                ? DragAction.Resize : DragAction.Move;
            if (gesture == DragAction.Move && Parent is UIElement parent)
            {
                dragSpace = parent;
                origin = pointer = args.GetCurrentPoint(parent).Position;
            }
        }
        args.Handled = true;
    }

    private void Moved(object sender, PointerRoutedEventArgs args)
    {
        if (pointerId != args.Pointer.PointerId || raster is not { } bitmap) return;
        pointer = args.GetCurrentPoint(dragSpace ?? canvas).Position;
        if (gesture == DragAction.Move)
        {
            var delta = Delta();
            transform.TranslateX = delta.X;
            transform.TranslateY = delta.Y;
        }
        if (gesture == DragAction.Crop)
        {
            var pixels = bitmap.SizeInPixels;
            var initial = figure.Visual.Crop.GetValueOrDefault();
            var changeX = (int)Math.Round((pointer.X - origin.X) / ActualWidth * pixels.Width);
            var changeY = (int)Math.Round((pointer.Y - origin.Y) / ActualHeight * pixels.Height);
            var left = edges.X < 0 ? Limit(initial.Left, changeX, pixels.Width - initial.Right) : initial.Left;
            var right = edges.X > 0 ? Limit(initial.Right, -changeX, pixels.Width - left) : initial.Right;
            var top = edges.Y < 0 ? Limit(initial.Top, changeY, pixels.Height - initial.Bottom) : initial.Top;
            var bottom = edges.Y > 0 ? Limit(initial.Bottom, -changeY, pixels.Height - top) : initial.Bottom;
            pendingCrop = new(left, top, right, bottom);
        }
        canvas.Invalidate();
        args.Handled = true;
    }

    private void Released(object sender, PointerRoutedEventArgs args)
    {
        if (pointerId != args.Pointer.PointerId) return;
        var action = gesture;
        var crop = pendingCrop;
        var delta = Delta();
        Cancel();
        canvas.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
        if (action == DragAction.Crop && crop.HasValue) CropCommitted?.Invoke(crop);
        else if (action == DragAction.Resize && Math.Abs(delta.X) > 2)
            WidthCommitted?.Invoke((byte)Math.Clamp(Math.Round((ActualWidth + delta.X) / availableWidth * 100), 5, 100));
        else if (action == DragAction.Move && (Math.Abs(delta.X) > 3 || Math.Abs(delta.Y) > 3))
            MoveCommitted?.Invoke(delta.X, delta.Y);
    }

    private void Cancel()
    {
        pointerId = null;
        pendingCrop = null;
        gesture = DragAction.None;
        dragSpace = null;
        transform.TranslateX = 0;
        transform.TranslateY = 0;
        canvas.Invalidate();
    }

    private Point Delta()
    {
        var x = pointer.X - origin.X;
        var y = pointer.Y - origin.Y;
        return new(Math.Abs(x) < 10 ? 0 : x, Math.Abs(y) < 8 ? 0 : y);
    }

    private static int Edge(double value, double from, double to, double tolerance) =>
        Math.Abs(value - from) <= tolerance ? -1 : Math.Abs(value - to) <= tolerance ? 1 : 0;

    private static uint Limit(uint value, int change, uint remaining) =>
        (uint)Math.Clamp((long)value + change, 0, Math.Max(0, (long)remaining - 1));

    private static Rect CropSource(CanvasBitmap bitmap, WordCrop? crop)
    {
        var bounds = bitmap.Bounds;
        var pixels = bitmap.SizeInPixels;
        var trim = crop.GetValueOrDefault();
        var left = trim.Left * bounds.Width / pixels.Width;
        var top = trim.Top * bounds.Height / pixels.Height;
        return new(left, top, Math.Max(1, bounds.Width - left - trim.Right * bounds.Width / pixels.Width),
            Math.Max(1, bounds.Height - top - trim.Bottom * bounds.Height / pixels.Height));
    }
}
