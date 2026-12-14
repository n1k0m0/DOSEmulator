// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
namespace DOSEmulator.Hardware;

/// <summary>A completed run of contiguous ATA sectors, timestamped in guest nanoseconds.</summary>
public readonly record struct AtaAccess(ulong Time, int Slot, long Lba, int Sectors, bool Write, bool Dma);

/// <summary>Owner-thread trace of recent successful transfers. Holds addresses and counts only.</summary>
public sealed class AtaActivityLog
{
    private readonly AtaAccess[] _history = new AtaAccess[128];
    private int _next, _count;
    private long _delivered;
    /// <summary>Total sectors read since monitoring started.</summary>
    public long Reads { get; private set; }
    /// <summary>Total sectors committed since monitoring started.</summary>
    public long Writes { get; private set; }

    /// <summary>Coalesces adjacent completions within a short burst without allocating on the disk path.</summary>
    internal void Record(ulong time, int slot, long lba, bool write, bool dma)
    {
        if (write) Writes++;
        else Reads++;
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
