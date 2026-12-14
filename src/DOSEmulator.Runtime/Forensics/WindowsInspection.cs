// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
namespace DOSEmulator.Runtime;

/// <summary>Reads the shared Win9x task arena, validating each task against its live thread and process.</summary>
internal static partial class WindowsInspection
{
    /// <summary>Identifies the mapped VMM device descriptor and its version before applying a Windows layout.</summary>
    public static GuestInspection? Read(GuestPages pages)
    {
        for (uint address = 0xc0000000; address < 0xc0100000; address += 4096)
        {
            var page = pages.Page(address);
            int offset = page.IndexOf("VMM     "u8);
            if (offset < 12 || page[offset - 4] != 4 || page[offset - 3] is not (0 or 10)) continue;
            byte minor = page[offset - 3];
            if (pages.Word32(address + (uint)offset - 8) != (0x00010400u | minor)) continue;
            bool win98 = minor == 10;
            string system = win98 ? "Windows 98 · 4.10" : "Windows 95 · 4.00";
            int build = KernelBuild(pages, minor);
            if (build > 0) system += $".{build}" + (win98 && build == 2222 ? " SE" : "");
            var processes = new List<GuestProcess>();
            var handles = new List<GuestHandle>();
            bool incomplete = ReadTasks(pages, win98, processes, handles);
            string evidence = $"VMM @ {address + offset - 12:X8} · Resident tasks and KERNEL32 handle slots";
            if (incomplete) evidence += " · Partial tables";
            var modules = ReadModules(pages, processes, out bool complete);
            return new(system, evidence, processes.ToArray(), handles.ToArray())
                { Modules = modules, ModulesComplete = complete };
        }
        return null;
    }

    /// <summary>Reads VS_FIXEDFILEINFO only from the mapped KERNEL32 version resource, if resident.</summary>
    private static int KernelBuild(GuestPages pages, byte minor)
    {
        const uint kernel = 0xbff70000;
        uint peOffset = pages.Word32(kernel + 0x3c);
        if ((pages.Word32(kernel) & 0xffff) != 0x5a4d || peOffset > 0x800 || pages.Word32(kernel + peOffset) != 0x4550) return 0;
        uint resource = pages.Word32(kernel + peOffset + 0x88);
        uint size = pages.Word32(kernel + peOffset + 0x8c);
        if (resource == 0 || (ulong)resource + size > 0x90000 || size < 64) return 0;
        uint root = kernel + resource, node = root;
        for (int level = 0; level < 3; level++)
        {
            uint counts = pages.Word32(node + 12);
            uint entries = (counts >> 16) + (counts & 0xffff);
            if (entries is 0 or > 256 || node + 16 + entries * 8 > root + size) return 0;
            uint entry = node + 16;
            if (level == 0)
            {
                while (entries > 0 && pages.Word32(entry) != 16) { entry += 8; entries--; }
                if (entries == 0) return 0;
            }
            uint link = pages.Word32(entry + 4);
            if (((link & 0x80000000) != 0) != (level < 2)) return 0;
            uint offset = link & 0x7fffffff;
            if (offset > size - 16) return 0;
            node = root + offset;
        }
        uint data = pages.Word32(node);
        if (data < resource || data > resource + size - 64) return 0;
        uint version = kernel + data + 40;
        if (pages.Word32(version) != 0xfeef04bd || pages.Word32(version + 8) != (0x40000u | minor)) return 0;
        return (int)(pages.Word32(version + 12) & 0xffff);
    }

    /// <summary>Finds paragraph-aligned Win16 TDBs, including those created for Win32 programs.</summary>
    private static bool ReadTasks(GuestPages pages, bool win98, List<GuestProcess> processes, List<GuestHandle> handles)
    {
        bool incomplete = false;
        var seen = new HashSet<uint>();
        int candidates = 0;
        for (uint address = 0x80000000; address < 0x81000000; address += 4096)
        {
            var page = pages.Page(address);
            int start = 0;
            while (start < page.Length)
            {
                int match = page[start..].IndexOf("TD"u8);
                if (match < 0) break;
                int signature = start + match;
                start = signature + 2;
                if ((signature & 15) != 10 || address + signature < 0x800000fa) continue;
                if (++candidates > 8192 || processes.Count == GuestInspection.ProcessLimit) return true;
                uint task = address + (uint)signature - 0xfa;
                uint thread = pages.Word32(task + 0x54);
                if (!Shared(thread) || pages.Word32(thread + 0x48) != 0x103) continue;
                uint tibOffset = win98 ? 8u : 16u;
                if ((pages.Word32(thread) & 0xffff) != (win98 ? 7 : 6) ||
                    pages.Word32(thread + tibOffset + 0x18) != thread + tibOffset) continue;
                uint process = pages.Word32(thread + tibOffset + 0x30);
                if (!Shared(process) || (pages.Word32(process) & 0xffff) != (win98 ? 6 : 5) ||
                    pages.Word32(process + 0x10) != 0x103 || (!win98 && pages.Word32(thread + 8) != process)) continue;
                int threads = (int)(pages.Word32(process + 0x2c) >> 16);
                if (threads == 0 || !seen.Add(process)) continue;
                string name = GuestInspection.Name(page.Slice(signature - 8, 8));
                processes.Add(new(name.Length == 0 ? "(unnamed)" : name, process, pages.Word32(process + 0x48), threads, null));
                incomplete |= !ReadHandles(pages, process, win98, handles);
            }
        }
        return incomplete;
    }

    /// <summary>Accepts aligned pointers within the shared Win9x user arena.</summary>
    private static bool Shared(uint address) => address is >= 0x80000000 and < 0xc0000000 && (address & 3) == 0;

    /// <summary>Decodes occupied slots, limiting work even when a guest supplies invalid lengths or aliases.</summary>
    private static bool ReadHandles(GuestPages pages, uint process, bool win98, List<GuestHandle> handles)
    {
        uint table = pages.Word32(process + 0x44);
        if (table is < 0x80000000 or > 0xfffeffff || (table & 3) != 0) return false;
        uint count = pages.Word32(table);
        if (count is 0 or > 65536) return false;
        bool complete = count <= 4096;
        for (int slot = 0; slot < Math.Min(count, 4096u); slot++)
        {
            if (handles.Count == GuestInspection.HandleLimit) return false;
            uint entry = table + 4 + (uint)slot * 8;
            uint obj = pages.Word32(entry + 4);
            if (obj == 0)
            {
                if (pages.Page(entry + 4).IsEmpty) complete = false;
                continue;
            }
            if (obj is < 0x80000000 or > 0xffffffdf || (obj & 3) != 0) { complete = false; continue; }
            uint header = pages.Word32(obj);
            int type = (int)(header & 0x7fff);
            if (type is 0 or > 64) { complete = false; continue; }
            string kind = Kind(type, win98);
            string target = "";
            if (kind == "File")
            {
                uint number = obj + (win98 ? 8u : 16u);
                if (pages.Page(number).IsEmpty) complete = false;
                else target = $"SFN {pages.Word32(number) & 0xffff:X4}";
                uint path = win98 ? 0 : pages.Word32(obj + 24);
                if (Shared(path)) target = FilePath(pages, path) ?? target;
            }
            string flags = pages.Page(entry).IsEmpty ? "—" : $"{pages.Word32(entry):X8}";
            handles.Add(new(process, slot, kind, target, obj, flags));
        }
        return complete;
    }

    /// <summary>Uses the optional Windows 95 file-object path only when fully resident and terminated.</summary>
    private static string? FilePath(GuestPages pages, uint address)
    {
        Span<byte> path = stackalloc byte[260];
        for (int i = 0; i < path.Length; i++, address++)
        {
            var page = pages.Page(address);
            if (page.IsEmpty) return null;
            byte value = page[(int)(address & 4095)];
            if (value == 0) return i >= 3 ? GuestInspection.Name(path[..i]) : null;
            if (value < 32) return null;
            path[i] = value;
        }
        return null;
    }

    /// <summary>Preserves the raw type number for objects outside the qualified KERNEL32 layouts.</summary>
    private static string Kind(int type, bool win98) => (win98, type) switch
    {
        (_, 1) => "Semaphore", (_, 2) => "Event", (_, 3) => "Mutex",
        (false, 5) or (true, 6) => "Process",
        (false, 6) or (true, 7) => "Thread",
        (false, 7) or (true, 8) => "File",
        (false, 8) or (true, 9) => "Directory watch",
        (false, 11) or (true, 13) => "File mapping",
        (false, 13) or (true, 15) => "Device",
        _ => $"Object {type}"
    };
}
