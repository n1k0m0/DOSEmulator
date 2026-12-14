// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Runtime.InteropServices;

namespace DOSEmulator.Runtime;

internal static partial class WindowsInspection
{
    /// <summary>Walks each PDB's MODREF list, checking backlinks and matching indices against the shared IMTE table.</summary>
    private static GuestModule[] ReadModules(GuestPages pages, List<GuestProcess> processes, out bool complete)
    {
        complete = true;
        if (processes.Count == 0) return [];
        uint heap = pages.Word32(processes[0].Address + 0x34);
        uint table = Shared(heap) && (heap & 4095) == 0 ? FindModuleTable(pages, heap) : 0;
        if (table == 0) { complete = false; return []; }
        var result = new List<GuestModule>();
        var loaded = new Dictionary<uint, (uint Base, string Path)>();
        var visited = new HashSet<uint>();
        foreach (var process in processes)
        {
            uint link = pages.Word32(process.Address + 0x4c);
            if (link == 0) complete = false;
            visited.Clear();
            while (link != 0)
            {
                if (!Shared(link) || visited.Count >= 512 || result.Count >= 4096 ||
                    !visited.Add(link) || pages.Word32(link + 0x18) != process.Address ||
                    pages.Page(link + 0x10).IsEmpty || pages.Page(link).IsEmpty) { complete = false; break; }
                uint index = pages.Word32(link + 0x10) & 0xffff;
                link = pages.Word32(link);
                if (index >= 4096) { complete = false; continue; }
                if (!loaded.TryGetValue(index, out var item))
                {
                    uint entry = pages.Word32(table + 4 * index);
                    if (ReadImage(pages, entry) is not { } image) { complete = false; continue; }
                    loaded.Add(index, item = image);
                }
                result.Add(new(process.Address, item.Base, item.Path));
            }
        }
        return result.ToArray();
    }

    /// <summary>Finds the loader array by its first entry and a second valid image within the resident shared heap.</summary>
    private static uint FindModuleTable(GuestPages pages, uint heap)
    {
        uint kernel = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            uint needle = pass == 0 ? 0xbff70000 : kernel;
            if (needle == 0) break;
            int matches = 0;
            for (uint offset = 0; offset < 0x400000; offset += 4096)
            {
                uint address = heap + offset;
                var words = MemoryMarshal.Cast<byte, uint>(pages.Page(address));
                int start = 0;
                while (start < words.Length)
                {
                    int i = words[start..].IndexOf(needle);
                    if (i < 0) break;
                    if (++matches > 512) return 0;
                    uint at = address + (uint)(start + i) * 4;
                    start += i + 1;
                    if (pass == 0)
                    {
                        if (ReadImage(pages, at - 0x24) is { } first &&
                            first.Path.EndsWith(@"\KERNEL32.DLL", StringComparison.OrdinalIgnoreCase))
                        { kernel = at - 0x24; break; }
                    }
                    else if (ReadImage(pages, pages.Word32(at + 4)) is { } second &&
                        second.Base != 0xbff70000 && second.Path.EndsWith(".DLL", StringComparison.OrdinalIgnoreCase))
                        return at;
                }
                if (pass == 0 && kernel != 0) break;
            }
        }
        return 0;
    }

    /// <summary>Checks an IMTE's base, PE header pointer, filename length and resident ANSI path.</summary>
    private static (uint Base, string Path)? ReadImage(GuestPages pages, uint entry)
    {
        if (!Shared(entry)) return null;
        uint image = pages.Word32(entry + 0x24);
        uint header = pages.Word32(entry + 4);
        uint path = pages.Word32(entry + 0x0c);
        uint length = pages.Word32(entry + 0x14) & 0xffff;
        // KERNEL32 can reference its own header. Other images often use a heap copy of the PE header.
        bool mappedHeader = header >= image && header - image < 0x10000;
        if (image is 0 or >= 0xc0000000 || (image & 0xfff) != 0 ||
            (!mappedHeader && (!Shared(header) || pages.Word32(header) != 0x4550)) ||
            path is < 0x80000000 or >= 0xc0000000 || length is < 3 or > 259) return null;
        string? text = FilePath(pages, path);
        return text?.Length == length ? (image, text) : null;
    }
}
