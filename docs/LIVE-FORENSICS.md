# Live forensics

Start a bootable PC first. Opening the executable without arguments runs the built-in boot test, which halts after it succeeds. Press **Ctrl+Alt+F10 → Saved Machines → Load PC** and select a bootable `.dospc.json` file. You can also launch a saved machine directly, for example with `.\DOSEmulator.exe --machine "D:\VMs\Win98\machine.dospc.json" --engine whpx` for a compatible Pentium PC. Use `--engine software` for a 486 PC.

Press **Ctrl+Alt+F10** and select **Live Forensics**. The emulator resumes and opens a separate Windows Forms window. Double-click a program under **Processes** to see its handles. Select **Files only** to hide devices and other objects. Clear the search field to see all owners again.

Monitoring defaults to off. Select the same menu entry or close the inspector to turn it off. If the inspector is open when you exit DOSE, it opens again on the next normal launch. Only this preference is saved in the host settings.

## Reading the results

- **System** shows the guest detected in memory. An unknown guest or an empty process list is normal during boot. The line below the version shows the supporting structures. *Partial tables* means that some entries were missing, invalid or beyond the inspection limits.
- **Processes** lists resident programs. DOS shows the program segment prefix (PSP), parent and main allocation. Windows shows the process database address (PDB), parent address and thread count. Addresses are hexadecimal, can be reused and are specific to the current guest. Program names come from eight-byte fields and can be abbreviated.
- **Open handles** shows occupied slots in each program's table. DOS shows the device or drive and short filename when available. Windows shows the object address and flags, with a path when available on Windows 95 or a system file number (SFN) for a file object. The slot is a table index. A blank name means that the target could not be resolved.
- **Disk activity** shows the 128 most recent groups of completed IDE hard disk transfers, newest first. Each row gives the last completion time on the guest clock, drive slot, direction, PIO or DMA mode, first logical sector and length. Adjacent sectors transferred within 10 ms of one another are grouped. The footer counts all transferred sectors while monitoring. Resetting or replacing the machine clears the history. Disk caching prevents reliable attribution of individual transfers to processes.

## Scope and limitations

Both the software and WHPX engines sample memory between execution slices, normally twice per second. The window receives metadata only. The inspector does not execute guest code, modify guest RAM, issue disk requests or save memory dumps. The guest continues to make its own writes as usual. A short-lived process or handle can appear and disappear between samples. Disk transfers are recorded at completion independently of the sampling interval.

DOS inspection uses conventional memory, the [DOS list of lists and system file table](https://fd.lod.bz/rbil/interrup/dos_kernel/2152.html), allocated memory blocks and each [program segment prefix and job file table](https://fd.lod.bz/rbil/interrup/dos_kernel/2126.html). It targets DOS 4+ layouts, tested with MS-DOS 6.22 and FreeDOS. The DOS version is the compatibility version reported in the root PSP when available. Matching kernel text can identify MS-DOS or a FreeDOS kernel build. Programs loaded entirely in upper memory can be missed.

Windows inspection uses the mapped VMM device descriptor to distinguish 4.00 and 4.10. A resident KERNEL32 version resource can supply a build number. The inspector uses separate layouts for Windows 95 and 98, following task, thread and process records into handle tables. See [Matt Pietrek's Windows 95 System Programming Secrets](https://manualzz.com/doc/46388115/microsoft-windows-system-programming-secrets-manual) for background on the Windows 95 structures. The scan covers the first 16 MiB of the shared arena through present 4 KiB pages. Other builds, paged-out data, shared Win16 tasks and DOS sessions inside Windows may yield incomplete results.

A sample is capped at 256 programs and 4,096 handles. Names use Western DOS and Windows code pages (850 and 1252). All results depend on guest-provided structures and can be misleading if the guest modifies or corrupts them.
