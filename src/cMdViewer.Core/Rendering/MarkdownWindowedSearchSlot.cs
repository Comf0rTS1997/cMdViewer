namespace cMdViewer.Core.Rendering;

/// <summary>Lets one search run at a time: starting a search cancels the one before it.</summary>
internal sealed class MarkdownWindowedSearchSlot
{
    private readonly object gate = new();
    private CancellationTokenSource? current;

    /// <summary>Takes the slot, cancelling the search that held it; dispose the lease when the search is over.</summary>
    public Lease Begin(CancellationToken cancellationToken)
    {
        var mine = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (gate)
        {
            var previous = current;
            current = mine;

            // A finished search clears itself under this lock before it is disposed, so the one cancelled here is never disposed.
            previous?.Cancel();
        }

        return new Lease(this, mine);
    }

    private void Release(CancellationTokenSource owner)
    {
        lock (gate)
        {
            if (ReferenceEquals(current, owner))
            {
                current = null;
            }

            owner.Dispose();
        }
    }

    /// <summary>A search's claim on the slot; its token is cancelled when a later search takes over.</summary>
    internal readonly struct Lease(MarkdownWindowedSearchSlot slot, CancellationTokenSource owner) : IDisposable
    {
        public CancellationToken Token => owner.Token;

        public void Dispose() => slot.Release(owner);
    }
}
