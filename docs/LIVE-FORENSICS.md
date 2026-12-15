# Live forensics

Start a bootable PC first. Opening the executable without arguments runs the built-in boot test, which halts after it succeeds. Press **Ctrl+Alt+F10 → Saved Machines → Load PC** and select a bootable `.dospc.json` file. You can also launch a saved machine directly, for example with `.\DOSEmulator.exe --machine "D:\VMs\Win98\machine.dospc.json" --engine whpx` for a compatible Pentium PC. Use `--engine software` for a 486 PC.

Press **Ctrl+Alt+F10** and select **Live Forensics**. The emulator resumes and opens a separate Windows Forms window. Double-click a program under **Processes** to see its handles. Select **Files only** to hide devices and other objects. Clear the search field to see all owners again.

Monitoring defaults to off. Select the same menu entry or close the inspector to turn it off. If the inspector is open when you exit DOSE, it opens again on the next normal launch. Only this preference is saved in the host settings.

## Following a change

1. Open **Timeline** before starting a program. Choose **Process**, **Module**, **Handle**, **File** or **Disk** and type a name or path to narrow the results. **Freeze view** holds the visible history while recording continues. **Clear view** hides past entries. The most recent 2,048 observations are kept in memory per monitoring session. A reset or machine replacement starts a fresh history.
2. Select the program in **Tree & DLLs**. Parent links come from PSP or PDB records. Unresolved parents appear as separate roots. The right pane shows Win32 modules referenced by the selected process, including its executable when available, with guest paths and virtual base addresses. DOS programs have no Win32 module list.
3. Use **FAT files** to search the current IDE directory index. Double-click a file to filter **Timeline** by path. In a path such as `P1:\WINDOWS\SYSTEM.INI`, P1 means the first primary partition on the indicated disk. Guest drive letters can differ. The first cluster and last-write timestamp are directory metadata.
4. Open **RAM** and click a cell or enter a hexadecimal physical byte address and press **Enter**. Each cell represents 4 KiB. Orange marks a changed checksum, blue fades over subsequent scans and dark cells show no recent change. Gray excludes the video and ROM aperture. The selected page appears as hexadecimal and printable ASCII, with 16 bytes per row. **Page** moves by 4 KiB. Module base addresses are virtual and may refer to different physical pages.

## Tracking disk activity

Open **Disk heatmap** and choose an IDE hard disk. The first cell at the top left starts at logical sector (LBA) 0. Addresses increase from left to right, then continue on the next row. Each disk has up to 2,048 cells. The legend gives the sectors and bytes per cell. The last cell can be shorter.

- Cyan marks reads, orange marks writes and purple marks regions with both. Dark cells have no activity matching the filters. Choose **Reads only** or **Writes only** to isolate one direction.
- **Since monitoring** uses a logarithmic brightness scale based on the number of sectors transferred, including repeated accesses. **Last 10 s (guest)** shows only directions active in that interval. More recent activity is brighter. Pausing the guest stops the fade.
- Hover over a cell to preview its exact LBA range, lifetime read and write counts and last guest timestamps. Click to pin it, then use the arrow keys to move. **Esc** or **Follow latest** resumes tracking the newest transfer on that drive. Double-click a row under **Disk activity** to pin its first sector.

The map counts completed PIO and DMA sectors independently of the 128-entry transfer history, even across a timeline trace gap. It requires no additional disk reads. The colors describe access to the emulated IDE disk, including unpartitioned space. They do not indicate allocation or free space. Optical drives and floppies are excluded. Changing filters preserves all counts. A reset, a replacement PC or a new monitoring session starts a fresh map.

## What the timeline records

| Source | Meaning |
|---|---|
| RAM | A system label observed at the displayed guest time |
| RAM diff | A process, module or file handle first appeared or disappeared between samples. A record becoming nonresident can produce the same result. |
| ATA | A completed IDE transfer, grouped by disk, direction and estimated path within a refresh interval. The time is the last completion in the group. A trace gap indicates that the device buffer overflowed. |
| FAT diff | A directory entry appeared, disappeared or changed between index scans. A possible move matches the starting cluster, creation stamp and entry type on one partition. Cluster reuse can look similar. |

The initial index is a baseline. **Disk activity** shows the last known owner of the first sector of each range. A range can cross several files. Paths can be missing or stale during writes, especially before the corresponding directory update reaches disk. A data write that leaves directory metadata unchanged is visible as disk activity. No process attribution is inferred from sector activity.

## Reading the results

- **System** shows the guest detected in memory. An unknown guest or an empty process list is normal during boot. The line below the version shows the supporting structures. *Partial tables* means that some entries were missing, invalid or beyond the inspection limits.
- **Processes** lists resident programs. DOS shows the program segment prefix (PSP), parent and main allocation. Windows shows the process database address (PDB), parent address and thread count. Addresses are hexadecimal, can be reused and are specific to the current guest. Program names come from eight-byte fields and can be abbreviated.
- **Open handles** shows occupied slots in each program's table. DOS shows the device or drive and short filename when available. Windows shows the object address and flags, with a path when available on Windows 95 or a system file number (SFN) for a file object. The slot is a table index. A blank name means that the target could not be resolved.
- **Disk activity** shows the 128 most recent groups of completed IDE hard disk transfers, newest first. Each row gives the last completion time on the guest clock, drive slot, direction, PIO or DMA mode, first logical sector and length. Adjacent sectors transferred within 10 ms of one another are grouped. The footer counts all transferred sectors while monitoring. Resetting or replacing the machine clears the history. Disk caching prevents reliable attribution of individual transfers to processes.

## Scope and limitations

Both the software and WHPX engines sample memory between execution slices, normally twice per second. The window receives detached metadata and one read-only page of guest bytes. These bytes can contain private data. The inspector does not execute guest code, modify guest RAM, issue emulated ATA commands or save memory dumps. The guest continues to make its own writes as usual. A short-lived process or handle can appear and disappear between samples. Disk transfers are recorded at completion independently of the sampling interval.

The RAM map compares CRC32C checksums in batches of up to 4 MiB per owner visit. A sweep spans multiple execution slices. Changes that cancel out between scans or produce the same checksum can be missed. The map cannot distinguish reads, instruction execution or individual writes.

The FAT reader inspects committed sectors of the protected base and current overlay through the host block device. It supports 512-byte sectors on unpartitioned FAT12/16/32 disks and primary MBR FAT partitions, including checked VFAT names and fragmented chains. It rescans after metadata writes. A failed scan leaves the previous index marked stale. Per disk, the reader limits work to 65,536 directory entries, 65,536 metadata sector reads and 1,048,576 allocated clusters per pass. For the on-disk layout see the [Microsoft FAT specification](https://academy.cba.mit.edu/classes/networking_communications/SD/FAT.pdf).

DOS inspection uses conventional memory, the [DOS list of lists and system file table](https://fd.lod.bz/rbil/interrup/dos_kernel/2152.html), allocated memory blocks and each [program segment prefix and job file table](https://fd.lod.bz/rbil/interrup/dos_kernel/2126.html). It targets DOS 4+ layouts, tested with MS-DOS 6.22 and FreeDOS. The DOS version is the compatibility version reported in the root PSP when available. Matching kernel text can identify MS-DOS or a FreeDOS kernel build. Programs loaded entirely in upper memory can be missed.

Windows inspection uses the mapped VMM device descriptor to distinguish 4.00 and 4.10. A resident KERNEL32 version resource can supply a build number. The inspector uses separate layouts for Windows 95 and 98, following task, thread and process records into handle tables. See [Matt Pietrek's Windows 95 System Programming Secrets](https://manualzz.com/doc/46388115/microsoft-windows-system-programming-secrets-manual) for background on the Windows 95 structures. The scan covers the first 16 MiB of the shared arena through present 4 KiB pages. Other builds, paged-out data, shared Win16 tasks and DOS sessions inside Windows may yield incomplete results.

The loader view follows Win9x MODREF lists with process backlinks and resolves them through the shared IMTE table. It looks for the KERNEL32 entry in the first 4 MiB of the shared loader heap. Missing or invalid references yield a partial list. A sample is capped at 256 programs, 4,096 handles and 4,096 module references with at most 512 per program. Legacy names use Western DOS and Windows code pages (850 and 1252). All results depend on guest-provided structures and can be misleading if the guest modifies or corrupts them.
