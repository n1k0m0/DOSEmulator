// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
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

/// <summary>Owns the optional inspector thread and samples only on the emulation owner between execution windows.</summary>
internal sealed class ForensicsMonitor : IDisposable
{
    private readonly Thread _thread;
    private volatile bool _closed;
    private volatile bool _stop;
    private volatile ForensicSample? _latest;
    private readonly LiveInspector _inspector = new();
    private volatile int _page;
    private long _retry;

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
                else if (_latest is { } sample)
                {
                    form.Present(sample);
                    _page = form.RequestedPage;
                }
            };
            timer.Start();
            if (!_stop) Application.Run(form);
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { _closed = true; }
    }

    /// <summary>Publishes only detached samples and isolates diagnostic failures from the guest execution worker.</summary>
    internal void Observe(MachineSession session)
    {
        long now = Environment.TickCount64;
        if (_closed || now < _retry) return;
        try
        {
            if (_inspector.Observe(session, _page, now) is { } sample) _latest = sample;
        }
        catch (Exception error)
        {
            Detach();
            _retry = now + 3000;
            _latest = new(new("Inspection unavailable", error.Message, [], []), session.CpuEngine,
                session.Machine.Running, session.Machine.Profile.RamMiB, session.Machine.Scheduler.Now,
                0, 0, [], new(0, [], [], 0), [], [], "Unavailable", -1);
        }
    }

    /// <summary>Removes both drive observers while the owner is stopped or excluded by the main window lock.</summary>
    internal void Detach() => _inspector.Dispose();

    /// <summary>Stops the form on its own thread, releasing the last sample and all host controls.</summary>
    public void Dispose()
    {
        Detach();
        _stop = true;
        _thread.Join();
        _latest = null;
    }
}
