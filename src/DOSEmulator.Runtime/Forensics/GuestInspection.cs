// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Buffers.Binary;
using System.Text;

namespace DOSEmulator.Runtime;

/// <summary>One resident DOS program or a validated Windows task with a live process database.</summary>
public sealed record GuestProcess(string Name, uint Address, uint Parent, int Threads, int? ResidentBytes);

/// <summary>One occupied DOS job file slot or Windows handle table entry. A missing target means the name is unresolved.</summary>
public sealed record GuestHandle(uint Owner, int Slot, string Kind, string Target, uint Object, string Access);

/// <summary>One image referenced by the owner's Win9x module list, with its guest virtual base.</summary>
public sealed record GuestModule(uint Owner, uint Base, string Path);

/// <summary>Detached metadata from a single stopped owner boundary. No guest memory or device references escape.</summary>
public sealed record GuestInspection(string System, string Evidence, GuestProcess[] Processes, GuestHandle[] Handles)
{
    /// <summary>Validated module references only. DOS programs do not use the Win32 loader.</summary>
    public GuestModule[] Modules { get; init; } = [];
    /// <summary>Whether all visible Windows module chains could be resolved.</summary>
    public bool ModulesComplete { get; init; } = true;
    internal const int ProcessLimit = 256;
    internal const int HandleLimit = 4096;
    private static readonly Encoding Oem = CodePagesEncodingProvider.Instance.GetEncoding(850)!;
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>Uses the currently mapped Windows VMM or conventional DOS kernel tables. A label in a disk image is insufficient.</summary>
    public static GuestInspection Read(ReadOnlySpan<byte> ram, uint? pageDirectory)
    {
        if (pageDirectory is uint directory)
        {
            var pages = new GuestPages(ram, directory);
            if (WindowsInspection.Read(pages) is { } windows) return windows;
            // Paged DOS memory managers can relocate conventional memory below 640 KiB.
            byte[] conventional = new byte[0xa0000];
            for (int i = 0; i < conventional.Length; i += 4096)
                pages.Page((uint)i).CopyTo(conventional.AsSpan(i));
            return DosInspection.Read(conventional);
        }
        return DosInspection.Read(ram[..Math.Min(ram.Length, 0xa0000)]);
    }

    /// <summary>Converts a fixed ANSI/OEM field into a single printable label, excluding trailing padding.</summary>
    internal static string Name(ReadOnlySpan<byte> bytes, bool dos = false)
    {
        int end = bytes.IndexOf((byte)0);
        if (end >= 0) bytes = bytes[..end];
        bytes = bytes.Trim((byte)' ');
        return bytes.IsEmpty || bytes.IndexOfAnyInRange((byte)0, (byte)31) >= 0 ? "" : (dos ? Oem : Ansi).GetString(bytes);
    }
}

/// <summary>Read-only, non-PAE page walk over the current DRAM lease. Never sets accessed or dirty bits.</summary>
internal readonly ref struct GuestPages(ReadOnlySpan<byte> ram, uint directory)
{
    private readonly ReadOnlySpan<byte> _ram = ram;
    /// <summary>Returns a complete resident page or an empty span for a hole, MMIO aperture or invalid frame.</summary>
    private ReadOnlySpan<byte> Frame(uint address)
    {
        uint start = address & 0xfffff000;
        return start is >= 0xa0000 and < 0x100000 || (ulong)start + 4096 > (uint)_ram.Length
            ? default : _ram.Slice((int)start, 4096);
    }

    /// <summary>Resolves present 4 KiB pages using the guest's current page tables.</summary>
    public ReadOnlySpan<byte> Page(uint address)
    {
        var root = Frame(directory);
        if (root.IsEmpty) return default;
        uint pde = BinaryPrimitives.ReadUInt32LittleEndian(root[(int)(address >> 22 << 2)..]);
        if ((pde & 0x81) != 1) return default;
        var table = Frame(pde);
        if (table.IsEmpty) return default;
        uint pte = BinaryPrimitives.ReadUInt32LittleEndian(table[(int)((address >> 10) & 0xffc)..]);
        return (pte & 1) != 0 ? Frame(pte) : default;
    }

    /// <summary>Reads a naturally aligned field only when all four bytes are backed by resident RAM.</summary>
    public uint Word32(uint address)
    {
        if ((address & 3) != 0) return 0;
        var page = Page(address);
        return page.IsEmpty ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(page[(int)(address & 4095)..]);
    }
}
