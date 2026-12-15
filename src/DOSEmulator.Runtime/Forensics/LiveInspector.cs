// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Diagnostics;
using DOSEmulator.Hardware;

namespace DOSEmulator.Runtime;

/// <summary>A completed range and the last indexed FAT owner of its first sector.</summary>
public sealed record DiskRange(AtaAccess Transfer, string FirstPath);

/// <summary>Detached host data for one refresh. No live machine or drive reference crosses the thread boundary.</summary>
public sealed record ForensicSample(GuestInspection Guest, string Engine, bool Running, int RamMiB,
    ulong GuestTime, long Reads, long Writes, DiskRange[] Recent, RamView Memory,
    ForensicEvent[] Events, FatEntry[] Files, string FileStatus, long Epoch)
{
    /// <summary>Physical IDE activity since this monitoring epoch began, ordered by attached slot.</summary>
    public AtaHeatmap[] DiskMaps { get; init; } = [];
}

/// <summary>Bounded sampling on the emulation owner, between execution slices. One inspector belongs to one window.</summary>
public sealed class LiveInspector : IDisposable
{
    private PcMachine? _machine;
    private long _reset, _next, _epoch;
    private AtaActivityLog _disk = new();
    private ForensicHistory _history = new();
    private RamInspection _ram = new();
    private ForensicSample? _last;
    private readonly VolumeScan?[] _volumes = new VolumeScan?[4];
    private readonly Dictionary<(int Slot, string Path, bool Write), (ulong Time, long Sectors)> _bursts = [];
    private readonly Queue<DiskRange> _recent = new();
    private FatEntry[]? _files;

    /// <summary>Runs small independent scan steps, publishing on change of page, run state or a half-second deadline.</summary>
    public ForensicSample? Observe(MachineSession session, int pageAddress, long now)
    {
        var machine = session.Machine;
        if (_machine != machine || machine.HardwareResetCount != _reset) Start(machine);
        var ram = machine.Memory.PhysicalRam[..(int)machine.Memory.DecodedRamBytes];
        _ram.Advance(ram, now);
        ulong time = machine.Scheduler.Now;
        DrainDisk(time);
        foreach (var volume in _volumes)
            if (volume?.Advance(now, time, _history) == true) _files = null;
        if (_last is { } last && now < _next && last.Running == machine.Running)
        {
            if (last.Memory.Address == pageAddress) return null;
            return _last = last with { Memory = _ram.Read(ram, pageAddress) };
        }
        _next = now + 500;
        GuestInspection guest;
        try { guest = session.InspectGuest(); }
        catch (Exception error) { guest = new("Inspection unavailable", error.Message, [], []); }
        foreach (var (key, value) in _bursts)
            _history.Add(value.Time, "Disk", key.Write ? "Write" : "Read",
                $"IDE {key.Slot}  ·  {key.Path}  ·  {value.Sectors:N0} sectors", "ATA");
        _bursts.Clear();
        _history.Observe(time, guest);
        var disks = _volumes.OfType<VolumeScan>().ToArray();
        _files ??= disks.SelectMany(d => d.Index?.Entries.Values.AsEnumerable() ?? []).ToArray();
        string status = disks.Length == 0 ? "No IDE hard disks" : string.Join("    ·    ", disks.Select(d => d.Status));
        return _last = new(guest, session.CpuEngine, machine.Running, machine.Profile.RamMiB,
            time, _disk.Reads, _disk.Writes, _recent.Reverse().ToArray(), _ram.Read(ram, pageAddress),
            _history.Snapshot(), _files, status, _epoch) { DiskMaps = _disk.Heatmaps() };
    }

    /// <summary>Discards all historical state when the machine or reset epoch changes.</summary>
    private void Start(PcMachine machine)
    {
        Dispose();
        _machine = machine;
        _reset = machine.HardwareResetCount;
        _epoch++;
        _disk = new();
        _history = new();
        _ram = new();
        _bursts.Clear();
        _recent.Clear();
        for (int slot = 0; slot < _volumes.Length; slot++)
        {
            if (machine.DiskAt(slot) is not { } disk) continue;
            _volumes[slot] = new(disk, slot);
            _disk.TrackDisk(slot, disk.SectorCount);
        }
        machine.Ata.ObserveActivity(_disk);
        machine.SecondaryAta.ObserveActivity(_disk);
    }

    /// <summary>Splits transfers by file for the timeline and preserves contiguous device ranges separately.</summary>
    private void DrainDisk(ulong time)
    {
        Span<AtaAccess> pending = stackalloc AtaAccess[128];
        int count = _disk.Drain(pending, out long dropped);
        if (dropped > 0)
        {
            _history.Add(time, "Disk", "Trace gap", $"{dropped:N0} sectors beyond buffer capacity", "ATA");
            foreach (var drive in _volumes) drive?.Invalidate();
        }
        foreach (var a in pending[..count])
        {
            var volume = _volumes[a.Slot];
            var index = volume?.Index;
            if (a.Write && (index is null || index.Metadata(a.Lba, a.Sectors))) volume?.Invalidate();
            string path = index?.Describe(a.Lba) ?? "";
            if (_recent.Count == 128) _recent.Dequeue();
            _recent.Enqueue(new(a, path));
            for (int offset = 0; offset < a.Sectors; offset++)
            {
                string location = index?.Describe(a.Lba + offset) ?? "";
                if (location.Length == 0 || _bursts.Count >= 512) location = "[Unresolved / other]";
                var key = (a.Slot, location, a.Write);
                _bursts[key] = (a.Time, _bursts.GetValueOrDefault(key).Sectors + 1);
            }
        }
    }

    /// <summary>Detaches all disk instrumentation while the PC is stopped or excluded by the owner lock.</summary>
    public void Dispose()
    {
        _machine?.Ata.ObserveActivity(null);
        _machine?.SecondaryAta.ObserveActivity(null);
        foreach (var volume in _volumes) volume?.Dispose();
        Array.Clear(_volumes);
        _machine = null;
        _last = null;
        _files = null;
    }

    /// <summary>Builds a new index beside the published one and keeps the previous view on invalid or partial chains.</summary>
    private sealed class VolumeScan(IReadOnlyBlockDevice disk, int slot) : IDisposable
    {
        private FatIndex? _building;
        private IEnumerator<int>? _steps;
        private long _earliest;
        private bool _dirty = true;
        /// <summary>Most recent complete index of the selected IDE disk.</summary>
        internal FatIndex? Index { get; private set; }
        /// <summary>Reports availability independently for each medium.</summary>
        internal string Status { get; private set; } = $"IDE {slot}  ·  Indexing…";
        /// <summary>Coalesces metadata writes and requests a follow-up pass even during an existing scan.</summary>
        internal void Invalidate() => _dirty = true;

        /// <summary>Limits metadata reads by elapsed time and number of chain steps per owner visit.</summary>
        internal bool Advance(long now, ulong time, ForensicHistory history)
        {
            if (_steps is null)
            {
                if (!_dirty || now < _earliest) return false;
                _building = new(disk, slot);
                _steps = _building.Scan().GetEnumerator();
                _dirty = false;
                _earliest = now + 1000;
            }
            try
            {
                long start = Stopwatch.GetTimestamp();
                for (int step = 0; step < 4096; step++)
                {
                    if (!_steps.MoveNext())
                    {
                        var result = _building!;
                        Dispose();
                        if (Index is { } before) history.CompareFiles(time, before, result);
                        Index = result;
                        Status = $"IDE {slot}  ·  {result.Format}  ·  {result.Entries.Count:N0} entries";
                        return true;
                    }
                    if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 0.75) break;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                Dispose();
                Status = $"IDE {slot}  ·  {(Index is null ? "Index unavailable" : "Stale index")}  ·  {ex.Message}";
                _dirty = true;
                _earliest = now + 3000;
            }
            return false;
        }

        /// <summary>Releases only scan state, never the emulator's drive.</summary>
        public void Dispose()
        {
            _steps?.Dispose();
            _steps = null;
            _building = null;
        }
    }
}
