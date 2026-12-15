// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using DOSEmulator.Runtime;

namespace DOSEmulator;

/// <summary>Read-only host viewer. Its controls receive detached metadata and never access the live machine.</summary>
internal sealed partial class ForensicsForm : Form
{
    private static readonly Color Ink = Color.FromArgb(22, 36, 57);
    private static readonly Color Paper = Color.FromArgb(241, 245, 249);
    private readonly Label _system = new() { Text = "Waiting for guest", ForeColor = Color.White, AutoSize = true };
    private readonly Label _state = new() { AutoSize = true, ForeColor = Color.Aquamarine };
    private readonly Label _evidence = new() { ForeColor = Color.LightSteelBlue, AutoSize = true };
    private readonly Label _activity = new() { Dock = DockStyle.Bottom, Height = 38, TextAlign = ContentAlignment.MiddleLeft, Padding = new(15, 0, 0, 0) };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Padding = new(10, 7) };
    private readonly TextBox _search = new() { PlaceholderText = "Filter by program, file or address", Width = 295 };
    private readonly CheckBox _files = new() { Text = "Files only", AutoSize = true, Margin = new(12, 6, 4, 0) };
    private readonly DataGridView _processes = Grid("Program", "PSP / PDB", "Parent", "Threads", "Main block", "Handles");
    private readonly DataGridView _handles = Grid("Program", "Slot", "Type", "Name / SFN", "SFT / Object", "Access / flags");
    private readonly DataGridView _disk = Grid("Time", "IDE", "I/O", "Mode", "First LBA", "Sectors", "Bytes", "FAT path at first LBA");
    private readonly DiskHeatPanel _diskHeat = new() { Dock = DockStyle.Fill };
    private ForensicSample? _sample;
    private readonly Font _heading = new("Segoe UI", 16, FontStyle.Bold);
    private readonly Font _body = new("Segoe UI", 10);

    /// <summary>Creates a resizable native window with independently scrollable inspection views.</summary>
    internal ForensicsForm()
    {
        Text = "DOSE · Live forensics";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = _body;
        ForeColor = Ink;
        BackColor = Paper;
        ClientSize = new(940, 640);
        MinimumSize = new(900, 520);
        StartPosition = FormStartPosition.CenterScreen;
        _system.Font = _heading;
        var banner = new TableLayoutPanel
        {
            Dock = DockStyle.Top, BackColor = Ink, Height = 94, Padding = new(14, 11, 14, 10),
            ColumnCount = 2, RowCount = 2
        };
        banner.ColumnStyles.Add(new(SizeType.Percent, 100));
        banner.ColumnStyles.Add(new(SizeType.AutoSize));
        _state.Anchor = AnchorStyles.Right;
        banner.Controls.Add(_system, 0, 0);
        banner.Controls.Add(_state, 1, 0);
        banner.Controls.Add(_evidence, 0, 1);
        banner.SetColumnSpan(_evidence, 2);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new(14, 12, 14, 0) };
        body.Controls.Add(_tabs);
        Controls.AddRange([body, _activity, banner]);
        var programs = AddTab("Processes", _processes);
        programs.Controls.Add(new Label
        {
            Text = "Double-click a program to see its handles.", Dock = DockStyle.Top,
            Height = 38, TextAlign = ContentAlignment.MiddleLeft
        });
        var objects = AddTab("Open handles", _handles);
        var filter = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false };
        filter.Controls.AddRange([_search, _files]);
        objects.Controls.Add(filter);
        var activity = AddTab("Disk activity", _disk);
        activity.Controls.Add(new Label
        {
            Text = "Double-click a transfer to locate its first sector on the disk heatmap.",
            Dock = DockStyle.Top, Height = 38, TextAlign = ContentAlignment.MiddleLeft
        });
        var heatmap = AddTab("Disk heatmap", _diskHeat);
        _disk.CellDoubleClick += (_, e) =>
        {
            if (_sample is null || (uint)e.RowIndex >= _sample.Recent.Length) return;
            var transfer = _sample.Recent[e.RowIndex].Transfer;
            _tabs.SelectedTab = heatmap;
            _diskHeat.Locate(transfer.Slot, transfer.Lba);
        };
        _disk.Columns[1].FillWeight = 55;
        _disk.Columns[2].FillWeight = 65;
        _disk.Columns[3].FillWeight = 75;
        _disk.Columns[7].FillWeight = 315;
        BuildAnalysisTabs();
        _handles.Columns[3].FillWeight = 190;
        _handles.Columns[1].FillWeight = 55;
        _processes.Columns[0].FillWeight = 150;
        _search.TextChanged += (_, _) => ShowHandles();
        _files.CheckedChanged += (_, _) => ShowHandles();
        _processes.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || _sample is null) return;
            _search.Text = Address(_sample.Guest.Processes[e.RowIndex].Address);
            _files.Checked = false;
            _tabs.SelectedIndex = 1;
        };
    }

    /// <summary>Creates a tab whose table fills all available space below its optional toolbar.</summary>
    private TabPage AddTab(string title, Control grid)
    {
        var tab = new TabPage(title) { BackColor = Color.White, Padding = new(10) };
        tab.Controls.Add(grid);
        _tabs.TabPages.Add(tab);
        return tab;
    }

    /// <summary>Creates a non-editable table with stable row order across samples.</summary>
    private static DataGridView Grid(params string[] labels)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackgroundColor = Color.White,
            GridColor = Color.FromArgb(225, 232, 240), CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
            RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, ReadOnly = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            EnableHeadersVisualStyles = false
        };
        grid.RowTemplate.Height = 30;
        grid.DefaultCellStyle.Padding = new(5, 3, 5, 3);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(210, 233, 250);
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        grid.ColumnHeadersDefaultCellStyle.BackColor = Paper;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Paper;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Ink;
        grid.ColumnHeadersDefaultCellStyle.Padding = new(5, 6, 5, 6);
        foreach (string label in labels)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, SortMode = DataGridViewColumnSortMode.NotSortable });
        return grid;
    }

    /// <summary>Formats DOS segment identifiers and Windows process database pointers distinctly.</summary>
    private static string Address(uint address) => address <= ushort.MaxValue ? $"{address:X4}" : $"{address:X8}";

    /// <summary>Refreshes only changed views, preserving selection and scroll position across idle samples.</summary>
    internal void Present(ForensicSample sample)
    {
        if (ReferenceEquals(_sample, sample)) return;
        var previous = _sample;
        _sample = sample;
        PresentAnalysis(sample, previous);
        _diskHeat.Present(sample);
        var guest = sample.Guest;
        _system.Text = guest.System;
        _evidence.Text = guest.Evidence;
        _state.Text = $"{(sample.Running ? "LIVE" : "PAUSED")}   ·   {sample.Engine.ToUpperInvariant()}   ·   {sample.RamMiB} MiB RAM";
        _state.ForeColor = sample.Running ? Color.Aquamarine : Color.Khaki;
        _activity.Text = $"IDE since monitoring started     Read  {sample.Reads:N0} sectors     Written  {sample.Writes:N0} sectors     ·     Guest time  {sample.GuestTime / 1e9:N2} s";
        if (previous is null || !previous.Guest.Processes.SequenceEqual(guest.Processes) ||
            !previous.Guest.Handles.SequenceEqual(guest.Handles))
        {
            var counts = guest.Handles.CountBy(h => h.Owner).ToDictionary();
            if (guest.Processes.Length > 0)
            {
                bool dos = guest.Processes[0].ResidentBytes.HasValue;
                _processes.Columns[1].HeaderText = dos ? "PSP" : "PDB";
                _processes.Columns[3].Visible = !dos;
                _processes.Columns[4].Visible = dos;
                _handles.Columns[4].HeaderText = dos ? "SFT index" : "Object";
                _handles.Columns[5].HeaderText = dos ? "Access" : "Flags";
            }
            UpdateRows(_processes, guest.Processes.Select(p => new object[]
            {
                p.Name, Address(p.Address), p.Parent == 0 ? "—" : Address(p.Parent),
                p.Threads == 0 ? "—" : p.Threads, p.ResidentBytes is int bytes ? $"{bytes:N0} B" : "—",
                counts.GetValueOrDefault(p.Address)
            }));
            _tabs.TabPages[0].Text = $"Processes ({guest.Processes.Length})";
            ShowHandles();
        }
        if (previous is null || !previous.Recent.SequenceEqual(sample.Recent))
            UpdateRows(_disk, sample.Recent.Select(row =>
            {
                var a = row.Transfer;
                return new object[] { $"{a.Time / 1e9:N3}", a.Slot, a.Write ? "Write" : "Read", a.Dma ? "DMA" : "PIO",
                    a.Lba, a.Sectors, $"{a.Sectors * 512L:N0}", row.FirstPath };
            }));
    }

    /// <summary>Filters the current handle list by program, owner address, file target or object type.</summary>
    private void ShowHandles()
    {
        if (_sample is null) return;
        var guest = _sample.Guest;
        var owners = guest.Processes.ToDictionary(p => p.Address, p => p.Name);
        string query = _search.Text.Trim();
        var rows = new List<object[]>();
        foreach (var handle in guest.Handles)
        {
            if (_files.Checked && handle.Kind != "File") continue;
            string name = owners[handle.Owner];
            string id = Address(handle.Owner);
            if (query.Length > 0 && !name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !handle.Target.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !handle.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !id.Equals(query, StringComparison.OrdinalIgnoreCase)) continue;
            rows.Add([name, handle.Slot, handle.Kind, handle.Target, Address(handle.Object), handle.Access]);
        }
        UpdateRows(_handles, rows);
        _tabs.TabPages[1].Text = $"Open handles ({rows.Count})";
    }

    /// <summary>Reuses grid rows so an inspector reading a busy guest keeps the current viewport.</summary>
    private static void UpdateRows(DataGridView grid, IEnumerable<object[]> rows)
    {
        int index = 0;
        foreach (var row in rows)
        {
            if (index == grid.RowCount) grid.Rows.Add(row);
            else grid.Rows[index].SetValues(row);
            index++;
        }
        if (grid.RowCount > index) grid.RowCount = index;
    }

    /// <summary>Releases the two fonts owned by this form when the separate message loop ends.</summary>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _heading.Dispose(); _body.Dispose(); }
    }
}
