// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Buffers.Binary;
using System.Text;
using DOSEmulator.Hardware;

namespace DOSEmulator.Runtime;

/// <summary>A directory entry from an IDE volume, including the raw FAT creation and last-write timestamps.</summary>
public sealed record FatEntry(int Slot, string Path, bool Directory, uint Size, int Cluster, uint Created, uint Modified);

/// <summary>Builds a bounded, read-only view of the committed base plus journal, bypassing emulated ATA commands.</summary>
internal sealed class FatIndex(IReadOnlyBlockDevice disk, int slot)
{
    private readonly List<Volume> _volumes = [];
    private int _allocated, _sectors;
    internal readonly Dictionary<string, FatEntry> Entries = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Identifies the volumes whose directory walks have completed.</summary>
    internal string Format => _volumes.Count == 0 ? "No supported FAT volume" :
        string.Join(", ", _volumes.Select(v => $"FAT{v.Bits}"));

    /// <summary>Reads one metadata sector without disturbing the ATA task file or guest counters.</summary>
    private byte[] Read(long lba)
    {
        if (lba < 0 || lba >= disk.SectorCount || ++_sectors > 65536)
            throw new InvalidDataException("FAT metadata limit");
        var data = new byte[512];
        disk.ReadSector(lba, data);
        return data;
    }

    /// <summary>Recognizes an unpartitioned FAT disk or up to four primary MBR partitions.</summary>
    internal IEnumerable<int> Scan()
    {
        var first = Read(0);
        if (Word(first, 510) != 0xaa55) yield break;
        if (!AddVolume(first, 0, disk.SectorCount, @"\"))
        {
            for (int i = 0; i < 4; i++)
            {
                int offset = 446 + i * 16;
                if (first[offset + 4] is not (1 or 4 or 6 or 0x0b or 0x0c or 0x0e)) continue;
                long start = Dword(first, offset + 8), length = Dword(first, offset + 12);
                if (start == 0 || length == 0 || start + length > disk.SectorCount) continue;
                AddVolume(Read(start), start, length, $@"P{i + 1}:\");
                yield return 0;
            }
        }
        foreach (var volume in _volumes)
            foreach (var step in volume.Walk(this)) yield return step;
    }

    /// <summary>Checks BPB geometry and bounds before using any cluster or table offsets.</summary>
    private bool AddVolume(byte[] boot, long start, long length, string prefix)
    {
        int spc = boot[13], reserved = Word(boot, 14), copies = boot[16], root = Word(boot, 17);
        long total = Word(boot, 19), fat = Word(boot, 22);
        if (total == 0) total = Dword(boot, 32);
        if (fat == 0) fat = Dword(boot, 36);
        long table = start + reserved, fixedRoot = table + copies * fat;
        long data = fixedRoot + (root + 15) / 16;
        if (Word(boot, 510) != 0xaa55 || Word(boot, 11) != 512 || spc is 0 or > 128 ||
            (spc & (spc - 1)) != 0 || copies is < 1 or > 4 || reserved == 0 ||
            fat == 0 || total > length || data >= start + total) return false;
        int clusters = (int)Math.Min(int.MaxValue, (start + total - data) / spc);
        int bits = clusters < 4085 ? 12 : clusters < 65525 ? 16 : 32;
        if (clusters is < 1 or > 0xffffff5 || (clusters + 2L) * bits > fat * 4096 ||
            (bits == 32) != (root == 0) || (bits == 32) != (Word(boot, 22) == 0)) return false;
        int rootCluster = bits == 32 ? (int)(Dword(boot, 44) & 0x0fffffff) : 0;
        if (bits == 32)
        {
            if (rootCluster < 2 || rootCluster >= clusters + 2) return false;
            int flags = Word(boot, 40);
            if ((flags & 0x80) != 0)
            {
                if ((flags & 15) >= copies) return false;
                table += (flags & 15) * fat;
            }
        }
        _volumes.Add(new(start, table, fixedRoot, data, spc, clusters, bits, rootCluster, prefix));
        return true;
    }

    /// <summary>Maps a completed sector to a path or a reserved filesystem area.</summary>
    internal string Describe(long lba)
    {
        foreach (var volume in _volumes)
            if (volume.NameAt(lba) is { } path) return path;
        return lba == 0 ? "[Boot / MBR]" : "";
    }

    /// <summary>Returns true if a write intersects a directory, FAT, boot sector or partition table.</summary>
    internal bool Metadata(long lba, int sectors) => lba == 0 ||
        _volumes.Any(v => v.IntersectsMetadata(lba, lba + sectors - 1));

    /// <summary>Reads an unsigned little-endian word from a verified 512-byte sector.</summary>
    private static int Word(byte[] b, int i) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(i));
    /// <summary>Reads an unsigned little-endian double word from a verified 512-byte sector.</summary>
    private static uint Dword(byte[] b, int i) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(i));

    /// <summary>One cluster namespace. Directory traversal and FAT link following yield between bounded units of work.</summary>
    private sealed class Volume(long start, long table, long fixedRoot, long data, int spc,
        int clusters, int bits, int root, string prefix)
    {
        internal readonly int Bits = bits;
        private readonly Dictionary<int, string> _paths = [];
        private readonly HashSet<int> _directories = [];
        private readonly Dictionary<long, byte[]> _cache = [];

        /// <summary>Reports the prior indexed owner of a data cluster, including fragmented files.</summary>
        internal string? NameAt(long lba)
        {
            if (lba < start || lba >= data + (long)clusters * spc) return null;
            if (lba < data) return lba < table ? "[Boot / reserved]" : lba < fixedRoot ? "[FAT]" : prefix;
            return _paths.GetValueOrDefault(2 + (int)((lba - data) / spc));
        }

        /// <summary>Checks a contiguous range against the volume's known metadata clusters.</summary>
        internal bool IntersectsMetadata(long first, long last)
        {
            if (first > last || first >= data + (long)clusters * spc || last < start) return false;
            if (first < data || last - first > 4096) return true;
            for (long i = (first - data) / spc; i <= (last - data) / spc; i++)
                if (_directories.Contains((int)i + 2)) return true;
            return false;
        }

        /// <summary>Follows packed FAT12 entries across sector boundaries and masks the reserved FAT32 bits.</summary>
        private int Next(FatIndex index, int cluster)
        {
            long offset = (long)cluster * Bits / 8;
            uint value = 0;
            for (int i = 0; i < (Bits == 32 ? 4 : 2); i++)
            {
                long sector = table + (offset + i) / 512;
                if (!_cache.TryGetValue(sector, out var bytes))
                {
                    if (_cache.Count >= 8192) throw new InvalidDataException("FAT cache limit");
                    _cache[sector] = bytes = index.Read(sector);
                }
                value |= (uint)bytes[(offset + i) % 512] << (8 * i);
            }
            return Bits switch
            {
                12 => (int)(value >> (4 * (cluster & 1))) & 0xfff,
                16 => (int)value, _ => (int)(value & 0x0fffffff)
            };
        }

        /// <summary>Indexes bounded chains, rejecting loops, cross-linked data, invalid names and oversized directory trees.</summary>
        internal IEnumerable<int> Walk(FatIndex index)
        {
            var queue = new Queue<(int Cluster, string Path, bool Directory)>();
            queue.Enqueue((root, prefix, true));
            var names = new LongName();
            while (queue.TryDequeue(out var item))
            {
                int cluster = item.Cluster;
                bool directory = item.Directory;
                names.Reset();
                while (true)
                {
                    bool fixedArea = cluster == 0 && item.Path == prefix;
                    if (!fixedArea)
                    {
                        if (cluster < 2 || cluster >= clusters + 2 || ++index._allocated > 1_048_576 ||
                            !_paths.TryAdd(cluster, item.Path)) throw new InvalidDataException("Invalid or oversized FAT chain");
                        if (item.Directory) _directories.Add(cluster);
                    }
                    long lba = fixedArea ? fixedRoot : data + (long)(cluster - 2) * spc;
                    int count = fixedArea ? (int)(data - fixedRoot) : spc;
                    for (int j = 0; directory && j < count; j++)
                    {
                        var bytes = index.Read(lba + j);
                        for (int p = 0; p < 512; p += 32)
                        {
                            if (bytes[p] == 0) { directory = false; break; }
                            byte attr = bytes[p + 11];
                            if (bytes[p] == 0xe5) { names.Reset(); continue; }
                            if (attr == 15) { names.Part(bytes, p); continue; }
                            string name = names.Finish(bytes, p);
                            if ((attr & 8) != 0 || name is "" or "." or ".." || name.IndexOfAny(['\\', '/']) >= 0) continue;
                            int child = Word(bytes, p + 26);
                            if (Bits == 32) child |= (Word(bytes, p + 20) & 4095) << 16;
                            bool folder = (attr & 16) != 0;
                            string path = item.Path + name;
                            if (path.Length > 1024 || index.Entries.Count >= 65536)
                                throw new InvalidDataException("FAT directory limit");
                            var entry = new FatEntry(index._slot, path, folder, Dword(bytes, p + 28),
                                child, Dword(bytes, p + 14), Dword(bytes, p + 22));
                            if (!index.Entries.TryAdd(path, entry)) throw new InvalidDataException("Duplicate FAT entry");
                            if (child >= 2) queue.Enqueue((child, folder ? path + @"\" : path, folder));
                        }
                        yield return 1;
                    }
                    if (fixedArea) break;
                    cluster = Next(index, cluster);
                    yield return 1;
                    if (cluster >= (Bits == 12 ? 0xff8 : Bits == 16 ? 0xfff8 : 0xffffff8)) break;
                }
            }
            _cache.Clear();
        }
    }

    private readonly int _slot = slot;

    /// <summary>Assembles VFAT parts only in descending order with a matching short-name checksum.</summary>
    private sealed class LongName
    {
        private readonly char[] _value = new char[260];
        private int _next = -1, _check;
        /// <summary>Discards incomplete names at a deleted entry or directory boundary.</summary>
        internal void Reset() => _next = -1;
        /// <summary>Copies thirteen UTF-16 code units from the three VFAT name fields.</summary>
        internal void Part(byte[] b, int p)
        {
            int order = b[p] & 0x3f;
            if ((b[p] & 0x40) != 0)
            {
                _next = order; _check = b[p + 13];
                Array.Clear(_value);
            }
            if (order != _next || order is < 1 or > 20 || _check != b[p + 13]) { Reset(); return; }
            int position = --_next * 13;
            for (int i = 0; i < 13; i++)
                _value[position + i] = (char)Word(b, p + (i < 5 ? 1 : i < 11 ? 4 : 6) + 2 * i);
        }

        /// <summary>Uses the checked long name or the on-disk OEM 8.3 alias.</summary>
        internal string Finish(byte[] b, int p)
        {
            if (_next == 0)
            {
                int value = 0;
                for (int i = 0; i < 11; i++) value = (((value >> 1) | (value << 7)) + b[p + i]) & 255;
                Reset();
                if (value == _check)
                {
                    int length = _value.AsSpan().IndexOfAny('\0', '\uffff');
                    if (length is > 0 and <= 255 && !_value.AsSpan(0, length).ContainsAnyInRange('\0', '\u001f'))
                        return new(_value, 0, length);
                }
            }
            Reset();
            string stem = GuestInspection.Name(b.AsSpan(p, 8), dos: true);
            string extension = GuestInspection.Name(b.AsSpan(p + 8, 3), dos: true);
            return extension.Length == 0 ? stem : stem + "." + extension;
        }
    }
}
