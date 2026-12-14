// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
namespace DOSEmulator.Runtime;

/// <summary>Guest-clock observation. Source distinguishes a completed transfer from a state comparison.</summary>
public sealed record ForensicEvent(long Sequence, ulong Time, string Category, string Action, string Detail, string Source);

/// <summary>Bounded event history for a single PC and reset epoch, including independent process and filesystem observations.</summary>
internal sealed class ForensicHistory
{
    private readonly Queue<ForensicEvent> _events = new();
    private GuestInspection? _previous;
    private long _sequence;
    private ForensicEvent[]? _snapshot;

    /// <summary>Keeps immutable entries ordered by the guest clock, with most recent observations first.</summary>
    internal ForensicEvent[] Snapshot() => _snapshot ??= _events.OrderByDescending(e => e.Time).ThenByDescending(e => e.Sequence).ToArray();

    /// <summary>Adds one bounded event without retaining the memory or disk objects that produced it.</summary>
    internal void Add(ulong time, string category, string action, string detail, string source)
    {
        if (_events.Count == 2048) _events.Dequeue();
        _events.Enqueue(new(++_sequence, time, category, action, detail, source));
        _snapshot = null;
    }

    /// <summary>Compares resident identities, including re-used slots and process addresses. The first valid sample is a baseline.</summary>
    internal void Observe(ulong time, GuestInspection guest)
    {
        if (guest.System == "Inspection unavailable") return;
        var old = _previous;
        _previous = guest;
        if (old?.System != guest.System) Add(time, "System", "Detected", guest.System, "RAM");
        if (old is null || old.Processes.Length == 0 && guest.Processes.Length == 0) return;
        if (guest.System == "Unknown guest" || old.System == "Unknown guest") return;
        Changes(time, "Process", old.Processes.Select(p => (p.Address, p.Name)), guest.Processes.Select(p => (p.Address, p.Name)),
            item => $"{item.Name}  [{item.Address:X}]");
        if (old.ModulesComplete && guest.ModulesComplete)
            Changes(time, "Module", old.Modules, guest.Modules,
                m => $"{Owner(m.Owner, old, guest)}  ·  {m.Path}  [{m.Base:X8}]");
        if (!old.Evidence.Contains("Partial tables") && !guest.Evidence.Contains("Partial tables"))
            Changes(time, "Handle", old.Handles.Where(h => h.Kind == "File"), guest.Handles.Where(h => h.Kind == "File"),
                h => $"{Owner(h.Owner, old, guest)}  ·  slot {h.Slot}  ·  {h.Target}");
    }

    /// <summary>Resolves an owner from either side of the comparison, including disappearing programs.</summary>
    private static string Owner(uint address, GuestInspection before, GuestInspection after) =>
        (after.Processes.FirstOrDefault(p => p.Address == address) ?? before.Processes.FirstOrDefault(p => p.Address == address))?.Name
        + $" [{address:X}]";

    /// <summary>Uses observation language because a missing memory structure can also be nonresident.</summary>
    private void Changes<T>(ulong time, string category, IEnumerable<T> before, IEnumerable<T> after, Func<T, string> describe)
    {
        var previous = before.ToHashSet();
        var current = after.ToHashSet();
        foreach (var item in previous)
            if (!current.Contains(item)) Add(time, category, "No longer seen", describe(item), "RAM diff");
        foreach (var item in current)
            if (!previous.Contains(item)) Add(time, category, "First seen", describe(item), "RAM diff");
    }

    /// <summary>Reports a possible move only when a unique removed entry shares the new allocation and creation stamp.</summary>
    internal void CompareFiles(ulong time, FatIndex before, FatIndex after)
    {
        var missing = before.Entries.Values.Where(e => !after.Entries.ContainsKey(e.Path)).ToHashSet();
        var moved = missing.Where(e => e.Cluster >= 2).GroupBy(Key).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single());
        foreach (var entry in after.Entries.Values)
        {
            if (before.Entries.TryGetValue(entry.Path, out var previous))
            {
                if (previous != entry)
                    Add(time, "File", "Entry changed", $"IDE {entry.Slot}  ·  {entry.Path}  ({entry.Size:N0} B)", "FAT diff");
            }
            else if (moved.Remove(Key(entry), out var prior))
            {
                missing.Remove(prior);
                Add(time, "File", "Possible move", $"IDE {entry.Slot}  ·  {prior.Path} → {entry.Path}", "FAT diff");
            }
            else Add(time, "File", "Entry added", $"IDE {entry.Slot}  ·  {entry.Path}", "FAT diff");
        }
        foreach (var prior in missing)
            Add(time, "File", "Entry removed", $"IDE {prior.Slot}  ·  {prior.Path}", "FAT diff");

        // Match within a partition, never across independent FAT cluster namespaces.
        static (string, bool, int, uint) Key(FatEntry file) =>
            (file.Path[..file.Path.IndexOf('\\')], file.Directory, file.Cluster, file.Created);
    }
}
