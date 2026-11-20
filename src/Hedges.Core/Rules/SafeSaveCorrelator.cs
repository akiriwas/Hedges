namespace Hedges.Core.Rules;

public enum FileEventAction { IgnoreTransient, KeepInExistingHedge, EvaluateAutoOrganizeRules }

public sealed record CorrelatedFileDecision(
    FileEventAction Action,
    Guid? PreservedHedgeId,
    string FileName);

/// <summary>
/// Guards the Auto-Organize watcher pipeline against transient browser downloads (.crdownload/.tmp),
/// F2 renames of already-grouped files, and Office/editor atomic safe-saves (~WRL*.tmp -> delete -> rename) (FR-094, Docs 05 §3).
/// </summary>
public sealed class SafeSaveCorrelator
{
    private readonly TimeSpan _correlationWindow;
    private readonly Dictionary<string, (Guid HedgeId, DateTimeOffset ExpiresUtc)> _pendingRemovals =
        new(StringComparer.OrdinalIgnoreCase);

    private (Guid HedgeId, DateTimeOffset ExpiresUtc)? _pendingNewItemTarget;

    public SafeSaveCorrelator(TimeSpan? correlationWindow = null)
    {
        _correlationWindow = correlationWindow ?? TimeSpan.FromMilliseconds(500);
    }

    public static bool IsTransientTempFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        if (fileName.StartsWith("~$", StringComparison.Ordinal) ||
            fileName.StartsWith("~WRL", StringComparison.OrdinalIgnoreCase))
            return true;

        var ext = Path.GetExtension(fileName);
        return ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".partial", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>FR-123: Arms a short window so a localized "New -> ..." file lands directly in targetHedgeId.</summary>
    public void ArmNewItemInsideHedge(Guid targetHedgeId, DateTimeOffset nowUtc, TimeSpan? window = null)
    {
        _pendingNewItemTarget = (targetHedgeId, nowUtc + (window ?? TimeSpan.FromSeconds(5)));
    }

    public void RecordRemoval(string fileName, Guid? existingHedgeId, DateTimeOffset nowUtc)
    {
        PruneExpired(nowUtc);
        if (existingHedgeId.HasValue && !IsTransientTempFile(fileName))
        {
            _pendingRemovals[fileName] = (existingHedgeId.Value, nowUtc + _correlationWindow);
        }
    }

    public CorrelatedFileDecision OnFileRenamed(
        string oldFileName,
        string newFileName,
        Guid? oldItemHedgeId,
        DateTimeOffset nowUtc)
    {
        PruneExpired(nowUtc);
        if (IsTransientTempFile(newFileName))
            return new(FileEventAction.IgnoreTransient, null, newFileName);

        // Case 1: F2 rename of an item already inside a Hedge -> keep in same Hedge!
        if (oldItemHedgeId.HasValue)
            return new(FileEventAction.KeepInExistingHedge, oldItemHedgeId.Value, newFileName);

        // Case 2: Office/editor atomic safe-save (~WRL0001.tmp -> report.docx after report.docx was removed within 500ms).
        if (_pendingRemovals.Remove(newFileName, out var pending) && pending.ExpiresUtc >= nowUtc)
            return new(FileEventAction.KeepInExistingHedge, pending.HedgeId, newFileName);

        // Case 3: Browser finished downloading (.crdownload -> final.pdf) -> evaluate rules!
        return OnFileCreated(newFileName, existingHedgeId: null, nowUtc);
    }

    public CorrelatedFileDecision OnFileCreated(string fileName, Guid? existingHedgeId, DateTimeOffset nowUtc)
    {
        PruneExpired(nowUtc);
        if (IsTransientTempFile(fileName))
            return new(FileEventAction.IgnoreTransient, null, fileName);

        if (existingHedgeId.HasValue)
            return new(FileEventAction.KeepInExistingHedge, existingHedgeId.Value, fileName);

        // Safe-save via recreate within correlation window.
        if (_pendingRemovals.Remove(fileName, out var pending) && pending.ExpiresUtc >= nowUtc)
            return new(FileEventAction.KeepInExistingHedge, pending.HedgeId, fileName);

        // FR-123: New item created via right-click inside a specific Hedge.
        if (_pendingNewItemTarget is { } armed && armed.ExpiresUtc >= nowUtc)
        {
            _pendingNewItemTarget = null;
            return new(FileEventAction.KeepInExistingHedge, armed.HedgeId, fileName);
        }

        return new(FileEventAction.EvaluateAutoOrganizeRules, null, fileName);
    }

    private void PruneExpired(DateTimeOffset nowUtc)
    {
        if (_pendingRemovals.Count > 0)
        {
            List<string>? expired = null;
            foreach (var kv in _pendingRemovals)
            {
                if (kv.Value.ExpiresUtc < nowUtc)
                    (expired ??= []).Add(kv.Key);
            }
            if (expired is not null)
            {
                foreach (var k in expired) _pendingRemovals.Remove(k);
            }
        }

        if (_pendingNewItemTarget is { } armed && armed.ExpiresUtc < nowUtc)
            _pendingNewItemTarget = null;
    }
}
