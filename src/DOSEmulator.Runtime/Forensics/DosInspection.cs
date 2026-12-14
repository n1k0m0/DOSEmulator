// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Buffers.Binary;

namespace DOSEmulator.Runtime;

/// <summary>Reads DOS 4+ conventional memory through the list of lists, MCB chain, PSP and system file table.</summary>
internal static class DosInspection
{
    /// <summary>Validates the NUL driver, sector size and both table roots before following any DOS pointers.</summary>
    public static GuestInspection Read(ReadOnlySpan<byte> memory)
    {
        // Firmware can leave a complete MCB chain from a previous boot in conventional memory.
        int handler = memory.Length >= 0x88 ? Far(memory, 0x84) : 0;
        if (handler < 0x500 || handler is >= 0xf0000 and < 0x100000)
            return new("Unknown guest", "Waiting for a DOS INT 21h handler or a mapped Windows VMM", [], []);
        int start = 0x500;
        for (int attempt = 0; attempt < 64 && start < memory.Length; attempt++)
        {
            int offset = memory[start..].IndexOf("NUL     "u8);
            if (offset < 0) break;
            int lists = start + offset - 0x2c;
            start += offset + 8;
            if ((Word(memory, lists + 0x26) & 0x8004) != 0x8004 ||
                Word(memory, lists + 0x10) is not (512 or 1024 or 2048 or 4096)) continue;
            int mcb = Word(memory, lists - 2) * 16;
            int sft = Far(memory, lists + 4);
            if (mcb < 0x500 || mcb > memory.Length - 16 || memory[mcb] is not (0x4d or 0x5a) ||
                sft < 0x500 || sft > memory.Length - 6 || Word(memory, sft + 4) is 0 or > 255) continue;
            var files = new List<int>();
            bool complete = ReadSystemFiles(memory, sft, files);
            var programs = new List<GuestProcess>();
            var handles = new List<GuestHandle>();
            int version = 0;
            for (int block = 0; block < 4096; block++)
            {
                if (mcb > memory.Length - 16 || memory[mcb] is not (0x4d or 0x5a)) { complete = false; break; }
                int bytes = Word(memory, mcb + 3) * 16;
                int psp = mcb + 16;
                if (psp + bytes > memory.Length) { complete = false; break; }
                int owner = Word(memory, mcb + 1);
                if (owner == psp / 16 && bytes >= 256 && Word(memory, psp) == 0x20cd &&
                    Word(memory, psp + 0x50) == 0x21cd && memory[psp + 0x52] == 0xcb)
                {
                    if (programs.Count == GuestInspection.ProcessLimit) { complete = false; break; }
                    string name = GuestInspection.Name(memory.Slice(mcb + 8, 8), dos: true);
                    int parent = Word(memory, psp + 0x16);
                    programs.Add(new(name.Length == 0 ? "(unnamed)" : name, (uint)owner, (uint)parent, 0, bytes));
                    if (version == 0 || parent == owner) version = Word(memory, psp + 0x40);
                    complete &= ReadJobs(memory, psp, files, handles);
                }
                if (memory[mcb] == 0x5a) break;
                mcb = psp + bytes;
                if (block == 4095) complete = false;
            }
            if (programs.Count == 0) continue;
            string evidence = $"DOS lists @ {lists:X5} · MCB / PSP · JFT → SFT";
            if (!complete) evidence += " · Partial tables";
            return new(SystemName(memory, version), evidence, programs.ToArray(), handles.ToArray());
        }
        return new("Unknown guest", "Waiting for a mapped Windows VMM or active DOS program tables", [], []);
    }

    /// <summary>Reads the DOS compatibility version from the root PSP and recognizes a resident FreeDOS kernel banner.</summary>
    private static string SystemName(ReadOnlySpan<byte> memory, int version)
    {
        int major = version & 255, minor = version >> 8;
        string reported = major is >= 2 and <= 9 && minor <= 99 ? $" {major}.{minor:D2}" : "";
        var low = memory[..Math.Min(memory.Length, 0x10000)];
        ReadOnlySpan<byte> prefix = "FreeDOS kernel "u8;
        int offset = low.IndexOf(prefix);
        if (offset >= 0)
        {
            var tail = low[(offset + prefix.Length)..];
            int digits = 0;
            while (digits < Math.Min(tail.Length, 5) && tail[digits] is >= 48 and <= 57) digits++;
            if (digits >= 4) return $"FreeDOS kernel {GuestInspection.Name(tail[..digits])} · DOS{reported}";
        }
        ReadOnlySpan<byte> msDos = "MS-DOS Version "u8;
        int banner = low.IndexOf(msDos);
        if (reported.Length > 0 && banner >= 0 && banner + msDos.Length < low.Length &&
            low[banner + msDos.Length] == '0' + major) return "MS-DOS" + reported;
        return "DOS" + reported;
    }

    /// <summary>Maps global indices in the linked DOS 4+ SFT, including empty slots and terminating far pointers.</summary>
    private static bool ReadSystemFiles(ReadOnlySpan<byte> memory, int table, List<int> files)
    {
        var seen = new HashSet<int>();
        while (table >= 0x500 && table <= memory.Length - 6 && seen.Add(table))
        {
            int count = Word(memory, table + 4);
            if (count < 1 || table + 6 + count * 59 > memory.Length) return false;
            for (int i = 0; i < count && files.Count < 255; i++) files.Add(table + 6 + i * 59);
            if (Word(memory, table) == 0xffff || files.Count == 255) return true;
            table = Far(memory, table);
        }
        return false;
    }

    /// <summary>Resolves each occupied job slot, including duplicated and inherited device or file handles.</summary>
    private static bool ReadJobs(ReadOnlySpan<byte> memory, int psp, List<int> files, List<GuestHandle> handles)
    {
        int count = Word(memory, psp + 0x32);
        int jobs = Far(memory, psp + 0x34);
        if (count is 0 or > 255 || jobs < 0x500 || jobs + count > memory.Length) return false;
        bool complete = true;
        for (int slot = 0; slot < count; slot++)
        {
            int index = memory[jobs + slot];
            if (index == 255) continue;
            if (handles.Count == GuestInspection.HandleLimit) return false;
            if (index >= files.Count) { complete = false; continue; }
            int entry = files[index];
            if (Word(memory, entry) is 0 or 0xffff) { complete = false; continue; }
            int info = Word(memory, entry + 5);
            bool device = (info & 0x80) != 0;
            string name = GuestInspection.Name(memory.Slice(entry + 0x20, 8), dos: true);
            if (!device && name.Length > 0)
            {
                string extension = GuestInspection.Name(memory.Slice(entry + 0x28, 3), dos: true);
                if (extension.Length > 0) name += "." + extension;
                if ((info & 31) < 26) name = (char)('A' + (info & 31)) + ":" + name;
            }
            string access = (Word(memory, entry + 2) & 7) switch
            {
                0 => "Read", 1 => "Write", 2 => "Read/write", _ => "—"
            };
            handles.Add(new((uint)(psp / 16), slot, device ? "Device" : "File", name, (uint)index, access));
        }
        return complete;
    }

    /// <summary>Reads a little-endian word after the containing structure was bounds checked.</summary>
    private static int Word(ReadOnlySpan<byte> memory, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(memory[offset..]);

    /// <summary>Resolves a segment:offset pointer for the conventional memory view.</summary>
    private static int Far(ReadOnlySpan<byte> memory, int offset) => Word(memory, offset + 2) * 16 + Word(memory, offset);
}
