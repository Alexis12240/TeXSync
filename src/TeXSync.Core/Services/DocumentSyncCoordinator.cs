// SPDX-License-Identifier: Apache-2.0
namespace TeXSync.Core.Services;

public readonly record struct DocumentChange(Guid DocumentId, Guid OriginPaneId, ulong Revision);

public sealed class DocumentSyncCoordinator
{
    private Guid documentId = Guid.NewGuid();
    private ulong revision;

    // Called on the dispatcher that owns the panes. A new project invalidates queued changes.
    public void Reset()
    {
        documentId = Guid.NewGuid();
        revision = 0;
    }

    public DocumentChange Publish(Guid originPaneId) => new(documentId, originPaneId, checked(++revision));

    public bool ShouldApply(DocumentChange change, Guid paneId, ulong appliedRevision) =>
        change.DocumentId == documentId && !IsEcho(change, paneId, appliedRevision) &&
        change.Revision > appliedRevision;

    public bool IsEcho(DocumentChange change, Guid paneId, ulong appliedRevision) =>
        change.DocumentId == documentId && change.OriginPaneId == paneId && change.Revision <= appliedRevision;
}
