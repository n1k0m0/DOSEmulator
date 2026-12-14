// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Numerics;
using System.Runtime.InteropServices;

namespace DOSEmulator.Runtime;

/// <summary>Detached 4 KiB page and change history. Heat 255 marks the video/ROM aperture.</summary>
public sealed record RamView(int Address, byte[] Bytes, byte[] Heat, int Sweeps)
{
    public const int PageSize = 4096;
    public const byte Changed = 6;
    public const byte Unavailable = 255;
}

/// <summary>Compares physical RAM pages in small batches without enabling guest traps or retaining a second RAM image.</summary>
internal sealed class RamInspection
{
    private uint[] _hashes = [];
    private byte[] _heat = [];
    private int _cursor, _sweeps;
    private long _next;

    /// <summary>Limits each owner visit to 4 MiB, spacing the start of successive scans by at least 500 ms.</summary>
    internal void Advance(ReadOnlySpan<byte> ram, long now)
    {
        if (_cursor == 0 && now < _next) return;
        int pages = ram.Length / RamView.PageSize;
        if (_heat.Length != pages)
        {
            _hashes = new uint[pages];
            _heat = new byte[pages];
            _heat.AsSpan(160, 96).Fill(RamView.Unavailable);
            _sweeps = _cursor = 0;
        }
        if (_cursor == 0) _next = now + 500;
        int end = Math.Min(pages, _cursor + 1024);
        for (; _cursor < end; _cursor++)
        {
            if (_heat[_cursor] == RamView.Unavailable) continue;
            uint checksum = 0;
            var bytes = ram.Slice(_cursor * RamView.PageSize, RamView.PageSize);
            foreach (ulong word in MemoryMarshal.Cast<byte, ulong>(bytes))
                checksum = BitOperations.Crc32C(checksum, word);
            if (_sweeps != 0 && _hashes[_cursor] != checksum) _heat[_cursor] = RamView.Changed;
            else if (_heat[_cursor] > 0) _heat[_cursor]--;
            _hashes[_cursor] = checksum;
        }
        if (_cursor == pages) { _cursor = 0; _sweeps++; }
    }

    /// <summary>Copies only the requested physical page and the one-byte-per-page summary to the viewer.</summary>
    internal RamView Read(ReadOnlySpan<byte> ram, int requested)
    {
        int page = Math.Clamp(requested / RamView.PageSize, 0, _heat.Length - 1);
        int start = page * RamView.PageSize;
        byte[] bytes = _heat[page] == RamView.Unavailable ? [] : ram.Slice(start, RamView.PageSize).ToArray();
        return new(start, bytes, (byte[])_heat.Clone(), _sweeps);
    }
}
