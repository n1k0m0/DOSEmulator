// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
namespace DOSEmulator.Hardware;

/// <summary>A completed run of contiguous ATA sectors, timestamped in guest nanoseconds.</summary>
public readonly record struct AtaAccess(ulong Time, int Slot, long Lba, int Sectors, bool Write, bool Dma);

/// <summary>Completed sector counts and most recent guest nanoseconds for one contiguous disk region.</summary>
public readonly record struct AtaHeatCell(long Reads, long Writes, ulong LastRead, ulong LastWrite);

/// <summary>Detached activity by LBA, including the possibly shorter final region of one IDE disk.</summary>
public sealed record AtaHeatmap(int Slot, long SectorCount, long SectorsPerCell, ReadOnlyMemory<AtaHeatCell> Cells)
{
    /// <summary>Returns the cell containing the sector, or -1 outside this disk.</summary>
    public int CellAt(long lba) => lba < 0 || lba >= SectorCount ? -1 : (int)(lba / SectorsPerCell);

    /// <summary>Returns the inclusive bounds of a displayed cell.</summary>
    public (long First, long Last) Range(int cell)
    {
        if ((uint)cell >= Cells.Length) throw new ArgumentOutOfRangeException(nameof(cell));
        long first = cell * SectorsPerCell;
        return (first, first + Math.Min(SectorsPerCell, SectorCount - first) - 1);
    }
}

/// <summary>Owner-thread trace of recent successful transfers. Holds addresses and counts only.</summary>
public sealed class AtaActivityLog
{
    private readonly AtaAccess[] _history = new AtaAccess[128];
    private readonly DiskCounters?[] _disks = new DiskCounters?[4];
    private int _next, _count;
    private long _delivered;
    /// <summary>Total sectors read since monitoring started.</summary>
    public long Reads { get; private set; }
    /// <summary>Total sectors committed since monitoring started.</summary>
    public long Writes { get; private set; }

    /// <summary>Enables bounded sector accounting for an attached disk before the first monitored transfer.</summary>
    public void TrackDisk(int slot, long sectorCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorCount);
        _disks[slot] = new(slot, sectorCount);
    }

    /// <summary>Publishes only attached slots, reusing detached cells until another sector completes.</summary>
    public AtaHeatmap[] Heatmaps() => _disks.OfType<DiskCounters>().Select(d => d.Snapshot()).ToArray();

    /// <summary>One fixed allocation per disk, independent of capacity and of the rolling trace's retention.</summary>
    private sealed class DiskCounters
    {
        private const int MaxCells = 2048;
        private readonly int _slot;
        private readonly long _sectors, _width;
        private readonly AtaHeatCell[] _cells;
        private AtaHeatmap? _published;

        /// <summary>Rounds the sector count per region up so the last LBA always fits the map.</summary>
        internal DiskCounters(int slot, long sectors)
        {
            _slot = slot;
            _sectors = sectors;
            _width = 1 + (sectors - 1) / MaxCells;
            _cells = new AtaHeatCell[1 + (sectors - 1) / _width];
        }

        /// <summary>Accounts for one successful sector before the trace can merge or evict it.</summary>
        internal void Record(long lba, bool write, ulong time)
        {
            if ((ulong)lba >= (ulong)_sectors) return;
            ref var cell = ref _cells[lba / _width];
            cell = write ? cell with { Writes = cell.Writes + 1, LastWrite = time } :
                cell with { Reads = cell.Reads + 1, LastRead = time };
            _published = null;
        }

        /// <summary>Clones at most 64 KiB on a changed sample, never on a sector completion.</summary>
        internal AtaHeatmap Snapshot() => _published ??= new(_slot, _sectors, _width, _cells.AsSpan().ToArray());
    }

    /// <summary>Coalesces adjacent completions within a short burst without allocating on the disk path.</summary>
    internal void Record(ulong time, int slot, long lba, bool write, bool dma)
    {
        if (write) Writes++;
        else Reads++;
        _disks[slot]?.Record(lba, write, time);
        ref var previous = ref _history[(_next + _history.Length - 1) % _history.Length];
        if (_count > 0 && previous.Slot == slot && previous.Write == write && previous.Dma == dma &&
            previous.Lba + previous.Sectors == lba && time - previous.Time <= 10_000_000)
        {
            previous = previous with { Time = time, Sectors = previous.Sectors + 1 };
            return;
        }
        _history[_next] = new(time, slot, lba, 1, write, dma);
        _next = (_next + 1) % _history.Length;
        _count = Math.Min(_count + 1, _history.Length);
    }

    /// <summary>Copies completed ranges newest first so the UI never shares mutable emulator storage.</summary>
    public AtaAccess[] Recent()
    {
        var result = new AtaAccess[_count];
        for (int i = 0; i < result.Length; i++)
            result[i] = _history[(_next + _history.Length - 1 - i) % _history.Length];
        return result;
    }

    /// <summary>Returns newly completed sectors oldest first, splitting a coalesced burst at the last consumer boundary.</summary>
    public int Drain(Span<AtaAccess> output, out long dropped)
    {
        long remaining = Reads + Writes - _delivered;
        int n = 0;
        while (remaining > 0 && n < _count && n < output.Length)
        {
            var range = _history[(_next + _history.Length - 1 - n) % _history.Length];
            int sectors = (int)Math.Min(remaining, range.Sectors);
            output[n++] = range with { Lba = range.Lba + range.Sectors - sectors, Sectors = sectors };
            remaining -= sectors;
        }
        output[..n].Reverse();
        _delivered = Reads + Writes;
        dropped = remaining;
        return n;
    }
}
