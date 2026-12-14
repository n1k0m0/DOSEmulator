// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Buffers.Binary;
using DOSEmulator.Runtime;

/// <summary>Small owned fixtures for live memory interpretation and stale-structure rejection.</summary>
internal static class ForensicsTests
{
    /// <summary>Writes a word in the test fixture, never through an emulator device.</summary>
    private static void Put16(byte[] ram, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(ram.AsSpan(at), value);
    /// <summary>Prepares a page entry or guest field in little-endian order.</summary>
    private static void Put32(byte[] ram, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(ram.AsSpan(at), value);

    /// <summary>Exercises DOS and both Win9x layouts without original operating system files.</summary>
    public static void AddTo(Action<string, Action> test)
    {
        test("Forensics distinguishes the default completed test sector from a guest still booting", () =>
        {
            using var session = new MachineSession(MachineLaunch.Open(_ => null));
            if (session.InspectGuest().System == "Built-in boot test") throw new Exception("Test reported complete before boot.");
            session.Machine.RunSteps(100000);
            if (session.InspectGuest() is not { System: "Built-in boot test", Processes.Length: 0, Handles.Length: 0 } ||
                !session.Machine.Video.ReadText().Contains("SAVED MACHINES -> LOAD PC"))
                throw new Exception("Missing guidance after the default boot test.");
        });
        test("Forensics DOS linked SFT and external JFT exclude closed handles and unallocated PSP remnants", () =>
        {
            using var session = new MachineSession(PcMachine.CreateDemo());
            byte[] ram = session.Machine.Memory.Ram;
            const int lists = 0x900, block = 0x3000, psp = block + 16, file = 0x2206;
            Put16(ram, 0x84, 0x1500);
            Put16(ram, lists - 2, block / 16);
            Put16(ram, lists + 4, 0x2000);
            Put16(ram, lists + 0x10, 512);
            Put16(ram, lists + 0x26, 0x8004);
            "NUL     "u8.CopyTo(ram.AsSpan(lists + 0x2c));
            Put16(ram, 0x2000, 0x2200);
            Put16(ram, 0x2004, 5);
            Put16(ram, 0x2200, 0xffff);
            Put16(ram, 0x2204, 1);
            Put16(ram, file, 1);
            Put16(ram, file + 5, 2);
            "REPORT  TXT"u8.CopyTo(ram.AsSpan(file + 32));
            ram[block] = 0x5a;
            Put16(ram, block + 1, psp / 16);
            Put16(ram, block + 3, 0x100);
            "TEST"u8.CopyTo(ram.AsSpan(block + 8));
            Put16(ram, psp, 0x20cd);
            Put16(ram, psp + 0x40, 0x1606);
            Put16(ram, psp + 0x50, 0x21cd);
            ram[psp + 0x52] = 0xcb;
            Put16(ram, psp + 0x32, 32);
            Put16(ram, psp + 0x34, 0x4000);
            ram.AsSpan(0x4000, 32).Fill(255);
            ram[0x4017] = 5;
            byte[] before = ram.ToArray();
            int writes = 0;
            session.Machine.Memory.PhysicalRamWrite += (_, _) => writes++;
            var result = session.InspectGuest();
            if (result.System != "DOS 6.22" || result.Processes.Single().Name != "TEST" ||
                result.Handles.Single() is not { Slot: 23, Kind: "File", Target: "C:REPORT.TXT", Object: 5 } ||
                writes != 0 || !before.AsSpan().SequenceEqual(ram)) throw new Exception("Invalid or intrusive DOS observation.");
            Put16(ram, 0x86, 0xf000);
            if (session.InspectGuest().Processes.Length != 0) throw new Exception("Firmware vectors retained stale DOS data.");
            Put16(ram, 0x86, 0);
            "MS-DOS Version 6"u8.CopyTo(ram.AsSpan(0x1400));
            if (session.InspectGuest().System != "MS-DOS 6.22") throw new Exception("Missing MS-DOS kernel banner.");
            Put16(ram, 0x2200, 0x2000);
            ram[0x4017] = 255;
            if (session.InspectGuest().Handles.Length != 0) throw new Exception("Closed handle remained visible.");
            Put16(ram, block + 1, 0);
            if (session.InspectGuest().Processes.Length != 0) throw new Exception("Free block accepted as a live program.");
        });
        foreach (bool win98 in new[] { false, true })
            test($"Forensics Win{(win98 ? 98 : 95)} resolves resident tasks across pages and rejects dead threads", () => CheckWindows(win98));
    }

    /// <summary>Builds shared virtual mappings and separate physical frames with a task straddling a page boundary.</summary>
    private static void CheckWindows(bool win98)
    {
        byte[] ram = new byte[0x10000];
        const uint thread = 0x80002100, process = 0x80002300, table = 0x80002500, file = 0x80002600;
        Put32(ram, 0x1800, 0x2001);
        Put32(ram, 0x1c00, 0x3001);
        Put32(ram, 0x2000, 0x4001);
        Put32(ram, 0x2004, 0x7001);
        Put32(ram, 0x2008, 0x5001);
        Put32(ram, 0x3000, 0x6001);
        Put32(ram, 0x6004, win98 ? 0x1040au : 0x10400u);
        ram[0x6008] = 4;
        ram[0x6009] = win98 ? (byte)10 : (byte)0;
        "VMM     "u8.CopyTo(ram.AsSpan(0x600c));
        Put32(ram, 0x4fd4, thread);
        "SAMPLE  TD"u8.CopyTo(ram.AsSpan(0x7072));
        Put32(ram, 0x5100, win98 ? 7u : 6u);
        int tib = win98 ? 8 : 16;
        Put32(ram, 0x5100 + tib + 0x18, thread + (uint)tib);
        Put32(ram, 0x5100 + tib + 0x30, process);
        if (!win98) Put32(ram, 0x5108, process);
        Put32(ram, 0x5148, 0x103);
        Put32(ram, 0x5300, win98 ? 0x20006u : 5u);
        Put32(ram, 0x5310, 0x103);
        Put32(ram, 0x532c, 0x10001);
        Put32(ram, 0x5344, table);
        Put32(ram, 0x5500, 16);
        Put32(ram, 0x5520, file);
        Put32(ram, 0x5600, win98 ? 0x10008u : 7u);
        Put16(ram, win98 ? 0x5608 : 0x5610, 0x212);
        byte[] before = ram.ToArray();
        var result = GuestInspection.Read(ram, 0x1000);
        if (!result.System.StartsWith(win98 ? "Windows 98" : "Windows 95") ||
            result.Processes.Single() is not { Name: "SAMPLE", Address: process, Threads: 1 } ||
            result.Handles.Single() is not { Slot: 3, Target: "SFN 0212", Owner: process } ||
            !ram.AsSpan().SequenceEqual(before)) throw new Exception("Win9x traversal or page purity failed.");
        if (!win98)
        {
            Put32(ram, 0x5618, 0x80002700);
            @"C:\DATA\REPORT.TXT"u8.CopyTo(ram.AsSpan(0x5700));
            if (GuestInspection.Read(ram, 0x1000).Handles.Single().Target != @"C:\DATA\REPORT.TXT")
                throw new Exception("Resident file path did not resolve.");
        }
        Put32(ram, 0x5148, 0);
        if (GuestInspection.Read(ram, 0x1000).Processes.Length != 0) throw new Exception("Stale task was reported.");
        Put32(ram, 0x5148, 0x103);
        Put32(ram, 0x2008, 0xfffff001);
        if (GuestInspection.Read(ram, 0x1000).Handles.Length != 0) throw new Exception("Unmapped handle reported.");
    }
}
