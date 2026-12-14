// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using DOSEmulator.Hardware;
using DOSEmulator.Runtime;

namespace DOSEmulator;

public sealed partial class DosWindow
{
    private ForensicsMonitor? _forensics;

    /// <summary>Changes monitoring between owner slices and persists only the host window preference.</summary>
    private void SetForensics(bool enabled)
    {
        ForensicsMonitor? previous;
        lock (_gate)
        {
            previous = _forensics;
            _forensics = enabled ? new ForensicsMonitor() : null;
            previous?.Detach();
        }
        previous?.Dispose();
        if (previous?.Error is { } message) _notices.Enqueue("FORENSICS: " + message);
        if (_settings.LiveForensics == enabled) return;
        _settings = _settings with { LiveForensics = enabled };
        SaveSettings();
    }
}

/// <summary>One immutable presentation sample shared with the independent Windows message loop.</summary>
internal sealed record ForensicSample(GuestInspection Guest, string Engine, bool Running, int RamMiB,
    ulong GuestTime, long Reads, long Writes, AtaAccess[] Recent);

/// <summary>Owns the optional inspector thread and samples only on the emulation owner between execution windows.</summary>
internal sealed class ForensicsMonitor : IDisposable
{
    private readonly Thread _thread;
    private volatile bool _closed;
    private volatile bool _stop;
    private volatile ForensicSample? _latest;
    private PcMachine? _machine;
    private long _reset;
    private long _next;
    private AtaActivityLog _disk = new();

    /// <summary>Allows the main menu to follow a close from the inspector's title bar.</summary>
    internal bool Closed => _closed;
    /// <summary>Reports a window failure to the main overlay independently of the guest CPU.</summary>
    internal string? Error { get; private set; }

    /// <summary>Runs a modeless WinForms message pump separately from the OpenTK render thread.</summary>
    internal ForensicsMonitor()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "DOSE live forensics" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Consumes the latest sample only, without queuing UI work on the emulation thread.</summary>
    private void Run()
    {
        try
        {
            using var form = new ForensicsForm();
            using var timer = new System.Windows.Forms.Timer { Interval = 125 };
            timer.Tick += (_, _) =>
            {
                if (_stop) form.Close();
                else if (_latest is { } sample) form.Present(sample);
            };
            timer.Start();
            if (!_stop) Application.Run(form);
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { _closed = true; }
    }

    /// <summary>Starts fresh histories on reset or PC replacement and bounds RAM sampling to two reads per second.</summary>
    internal void Observe(MachineSession session)
    {
        if (_closed) return;
        var machine = session.Machine;
        long now = Environment.TickCount64;
        if (_machine != machine || machine.HardwareResetCount != _reset)
        {
            Detach();
            _machine = machine;
            _reset = machine.HardwareResetCount;
            _disk = new();
            machine.Ata.ObserveActivity(_disk);
            machine.SecondaryAta.ObserveActivity(_disk);
            _next = 0;
        }
        if (now < _next && _latest?.Running == machine.Running) return;
        _next = now + 500;
        GuestInspection guest;
        try { guest = session.InspectGuest(); }
        catch (Exception error)
        {
            // Diagnostics must never turn an unreadable sample into a CPU fault.
            guest = new("Inspection unavailable", error.Message, [], []);
        }
        _latest = new(guest, session.CpuEngine, machine.Running, machine.Profile.RamMiB,
            machine.Scheduler.Now, _disk.Reads, _disk.Writes, _disk.Recent());
    }

    /// <summary>Removes both drive observers while the owner is stopped or excluded by the main window lock.</summary>
    internal void Detach()
    {
        _machine?.Ata.ObserveActivity(null);
        _machine?.SecondaryAta.ObserveActivity(null);
        _machine = null;
    }

    /// <summary>Stops the form on its own thread, releasing the last sample and all host controls.</summary>
    public void Dispose()
    {
        Detach();
        _stop = true;
        _thread.Join();
        _latest = null;
    }
}
