// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Buffers.Binary;
using DOSEmulator.Hardware;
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
        test("Forensics RAM heatmap uses a baseline, honors holes and resets its history", CheckRam);
        test("Forensics disk heatmaps retain completed sectors across trace gaps and isolate IDE slots", CheckDiskMaps);
        test("Forensics FAT12 follows fragmented files and observes committed create, move and delete writes", CheckFiles);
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
            using var observer = new LiveInspector();
            var baseline = observer.Observe(session, 0, 0)!;
            if (baseline.Events.Any(e => e.Category is "Handle" or "Process")) throw new Exception("Invented startup events.");
            ram[0x4017] = 255;
            var diff = observer.Observe(session, 0, 500)!;
            if (!diff.Events.Any(e => e.Category == "Handle" && e.Action == "No longer seen" && e.Detail.Contains("REPORT.TXT")))
                throw new Exception("File slot removal was missed.");
            ram[0x4017] = 5;
            "NEXT    "u8.CopyTo(ram.AsSpan(block + 8));
            diff = observer.Observe(session, 0, 1000)!;
            if (diff.Events.Count(e => e.Category == "Process") != 2 || diff.Events.Count(e => e.Category == "Handle") != 2)
                throw new Exception("Reused PSP or reopened file slot was missed.");
            Put16(ram, 0x2200, 0x2000);
            ram[0x4017] = 255;
            if (session.InspectGuest().Handles.Length != 0) throw new Exception("Closed handle remained visible.");
            Put16(ram, block + 1, 0);
            if (session.InspectGuest().Processes.Length != 0) throw new Exception("Free block accepted as a live program.");
        });
        foreach (bool win98 in new[] { false, true })
            test($"Forensics Win{(win98 ? 98 : 95)} resolves resident tasks across pages and rejects dead threads", () => CheckWindows(win98));
    }

    /// <summary>Exercises the page request path without issuing a CPU memory access or a guest command.</summary>
    private static void CheckRam()
    {
        using var session = new MachineSession(PcMachine.CreateDemo());
        using var observer = new LiveInspector();
        var pc = session.Machine;
        var first = observer.Observe(session, 0x2000, 0)!;
        observer.Observe(session, 0x2000, 20);
        pc.Memory.Ram[0x2020] = 123;
        var changed = observer.Observe(session, 0x2000, 500)!;
        if (changed.Memory.Heat[2] != RamView.Changed || changed.Memory.Bytes[32] != 123 ||
            first.Memory.Bytes[32] == 123 || first.Memory.Heat[2] != 0 ||
            changed.Memory.Heat[1] != 0 || pc.Scheduler.Now != 0) throw new Exception("Invalid or intrusive RAM sweep.");
        var hole = observer.Observe(session, 0xa0000, 520)!;
        if (hole.Memory.Bytes.Length != 0 || hole.Memory.Heat[160] != RamView.Unavailable)
            throw new Exception("Video aperture reported as RAM.");
        pc.HardwareReset();
        var reset = observer.Observe(session, 0, 540)!;
        if (reset.Epoch == first.Epoch || reset.Memory.Heat[2] != 0 || reset.Recent.Length != 0)
            throw new Exception("History escaped reset.");
    }

    /// <summary>Exercises partial sectors, merged transfers, short final cells, ring overflow and a hardware reset.</summary>
    private static void CheckDiskMaps()
    {
        using var session = new MachineSession(PcMachine.CreateWithDisks(new(),
            [new MemoryDisk(new byte[4099 * 512], "odd"), null, null, new MemoryDisk(new byte[512], "tiny")]));
        var pc = session.Machine;
        using var probe = new LiveInspector();
        var initial = probe.Observe(session, 0, 0)!;
        if (initial.DiskMaps is not [{ Slot: 0, SectorsPerCell: 3 } first, { Slot: 3, SectorsPerCell: 1 }] ||
            first.Range(0) != (0, 2) || first.Range(first.Cells.Length - 1) != (4098, 4098) ||
            first.CellAt(-1) != -1 || first.CellAt(4099) != -1 || first.Cells.Length > 2048)
            throw new Exception("Disk geometry or drive order differs.");

        // Issue PIO reads directly on each channel, including a sample before the final word.
        void Read(int lba, int count = 1, bool slave = false)
        {
            var ata = slave ? pc.SecondaryAta : pc.Ata;
            ushort port = slave ? (ushort)0x170 : (ushort)0x1f0;
            ata.Write((ushort)(port + 6), slave ? 0xf0u : 0xe0u, 1);
            ata.Write((ushort)(port + 2), (uint)count, 1);
            ata.Write((ushort)(port + 3), (byte)lba, 1);
            ata.Write((ushort)(port + 4), (uint)lba >> 8, 1);
            ata.Write((ushort)(port + 7), 0x20, 1);
            for (int i = 0; i < count; i++)
            {
                pc.Scheduler.AdvanceTo(pc.Scheduler.Now + 5000);
                for (int word = 0; word < 255; word++) ata.Read(port, 2);
                if (lba == 2 && i == 0 && !ReferenceEquals(first, probe.Observe(session, 0, 500)!.DiskMaps[0]))
                    throw new Exception("A partial read changed the heatmap.");
                ata.Read(port, 2);
            }
        }
        Read(2, 3);
        Read(4098);
        for (int i = 0; i < 160; i++) Read(0, slave: true);
        var busy = probe.Observe(session, 0, 1000)!;
        var cells = busy.DiskMaps[0].Cells.Span;
        var tiny = busy.DiskMaps[1].Cells.Span[0];
        if (cells[0].Reads != 1 || cells[1].Reads != 2 || cells[^1].Reads != 1 ||
            tiny.Reads != 160 || tiny.Writes != 0 || tiny.LastRead != pc.Scheduler.Now ||
            busy.Reads != 164 || !busy.Events.Any(e => e.Action == "Trace gap") ||
            first.Cells.Span[0] != default || initial.DiskMaps[1].Cells.Span[0] != default)
            throw new Exception("Heat was lost, counted twice or shared with a previous sample.");
        pc.HardwareReset();
        var reset = probe.Observe(session, 0, 1100)!;
        if (reset.Epoch == busy.Epoch || reset.DiskMaps.Any(d => d.Cells.Span.ContainsAnyExcept(default(AtaHeatCell))))
            throw new Exception("Disk heat survived reset.");
    }

    /// <summary>Uses the real PIO commit boundary and a private copy-on-write disk with a tiny unpartitioned FAT12 volume.</summary>
    private static void CheckFiles()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dose-fat-{Guid.NewGuid():N}.img");
        byte[] image = new byte[128 * 512];
        Put16(image, 11, 512);
        image[13] = image[14] = image[16] = image[22] = 1;
        Put16(image, 17, 16);
        Put16(image, 19, 128);
        Put16(image, 510, 0xaa55);
        image[515] = 4;
        Put16(image, 518, 0xfff);
        File.WriteAllBytes(path, image);
        try
        {
            using var session = new MachineSession(new PcMachine(new(), new CopyOnWriteDisk(path, path + ".cow")));
            using var probe = new LiveInspector();
            var pc = session.Machine;
            long now = 0;
            // Progress the index regardless of wall-clock speed or first-call JIT cost.
            ForensicSample Sample()
            {
                ForensicSample? result = null;
                for (int i = 0; i < 10; i++) result = probe.Observe(session, 0, now += 500);
                return result!;
            }
            // Write or read one sector through the real primary master.
            void Transfer(int sector, byte[]? bytes)
            {
                var ata = pc.Ata;
                ata.Write(0x1f6, 0xe0, 1);
                ata.Write(0x1f2, 1, 1);
                ata.Write(0x1f3, (uint)sector, 1);
                ata.Write(0x1f7, bytes is null ? 0x20u : 0x30u, 1);
                pc.Scheduler.AdvanceTo(pc.Scheduler.Now + 5000);
                for (int i = 0; i < 512; i += 2)
                    if (bytes is null) ata.Read(0x1f0, 2);
                    else ata.Write(0x1f0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i)), 2);
                pc.Scheduler.AdvanceTo(pc.Scheduler.Now + 5000);
            }
            if (Sample().Files.Length != 0 || pc.Ata.ReadSectorCount != 0) throw new Exception("Unexpected guest read.");
            var root = new byte[512];
            "REPORT  TXT"u8.CopyTo(root.AsSpan(32));
            root[0] = 0x41;
            root[11] = 0x0f;
            for (int i = 32; i < 43; i++) root[13] = (byte)(((root[13] >> 1) | (root[13] << 7)) + root[i]);
            for (int i = 0; i < 13; i++) Put16(root, (i < 5 ? 1 : i < 11 ? 4 : 6) + 2 * i, "My Report.txt"[i]);
            Put16(root, 58, 2);
            Put32(root, 60, 1024);
            Transfer(2, root);
            var added = Sample();
            if (added.Files.Single().Path != @"\My Report.txt" || !added.Events.Any(e => e.Action == "Entry added"))
                throw new Exception("Missing VFAT create.");
            Transfer(5, null);
            if (Sample().Recent[0].FirstPath != @"\My Report.txt") throw new Exception("Fragmented cluster not resolved.");
            Transfer(2, null);
            var mixed = Sample().DiskMaps.Single().Cells.Span[2];
            if (mixed is not { Writes: 1, Reads: 1 } || mixed.LastWrite >= mixed.LastRead)
                throw new Exception("Sector activity lost its direction or last completion time.");
            root[0] = 0xe5;
            "CHANGED TXT"u8.CopyTo(root.AsSpan(32));
            Transfer(2, root);
            if (!Sample().Events.Any(e => e.Action == "Possible move")) throw new Exception("Missing FAT move.");
            Put32(root, 60, 900);
            Transfer(2, root);
            if (!Sample().Events.Any(e => e.Action == "Entry changed")) throw new Exception("Missing FAT update.");
            root[32] = 0xe5;
            Transfer(2, root);
            var removed = Sample();
            if (removed.Files.Length != 0 || !removed.Events.Any(e => e.Action == "Entry removed") ||
                removed.Reads != 2 || removed.Writes != 4 || removed.DiskMaps.Single().Cells.Span[2].Writes != 4 ||
                !File.ReadAllBytes(path).AsSpan().SequenceEqual(image))
                throw new Exception("Unexpected media writes, counters or stale file.");
        }
        finally { File.Delete(path + ".cow"); File.Delete(path); }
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
        Put32(ram, 0x5334, 0x80002000);
        Put32(ram, 0x534c, 0x80002800);
        Put32(ram, 0x5810, 1);
        Put32(ram, 0x5818, process);
        Put32(ram, 0x5900, 0x80002a00);
        Put32(ram, 0x5904, 0x80002b00);
        Put32(ram, 0x5a04, 0xbff70080);
        Put32(ram, 0x5a0c, 0x80002c00);
        Put32(ram, 0x5a14, 15);
        Put32(ram, 0x5a24, 0xbff70000);
        @"C:\KERNEL32.DLL"u8.CopyTo(ram.AsSpan(0x5c00));
        Put32(ram, 0x5b04, 0x80002e00);
        Put32(ram, 0x5e00, 0x4550);
        Put32(ram, 0x5b0c, 0x80002d00);
        Put32(ram, 0x5b14, 13);
        Put32(ram, 0x5b24, 0xbff20000);
        @"C:\SAMPLE.DLL"u8.CopyTo(ram.AsSpan(0x5d00));
        byte[] before = ram.ToArray();
        var result = GuestInspection.Read(ram, 0x1000);
        if (!result.System.StartsWith(win98 ? "Windows 98" : "Windows 95") ||
            result.Processes.Single() is not { Name: "SAMPLE", Address: process, Threads: 1 } ||
            result.Handles.Single() is not { Slot: 3, Target: "SFN 0212", Owner: process } ||
            !result.ModulesComplete || result.Modules.Single() is not { Owner: process, Path: @"C:\SAMPLE.DLL" } ||
            !ram.AsSpan().SequenceEqual(before)) throw new Exception("Win9x traversal or page purity failed.");
        Put32(ram, 0x5800, 0x80002800);
        if (GuestInspection.Read(ram, 0x1000).ModulesComplete) throw new Exception("Circular module list accepted.");
        Put32(ram, 0x5818, process + 4);
        if (GuestInspection.Read(ram, 0x1000).Modules.Length != 0) throw new Exception("Foreign module attributed to process.");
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
