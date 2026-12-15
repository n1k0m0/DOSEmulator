// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Numerics;
using DOSEmulator.Hardware;
using DOSEmulator.Runtime;

namespace DOSEmulator;

/// <summary>IDE sector activity in increasing LBA order, drawn entirely from detached monitoring samples.</summary>
internal sealed class DiskHeatPanel : Control
{
    private static readonly Color Idle = Color.FromArgb(36, 55, 79);
    private static readonly Color Read = Color.FromArgb(38, 209, 240);
    private static readonly Color Write = Color.FromArgb(255, 164, 58);
    private static readonly Color Both = Color.FromArgb(204, 139, 255);
    private readonly FlowLayoutPanel _bar = new() { Dock = DockStyle.Top, Height = 40, WrapContents = false };
    private readonly ComboBox _drive = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 178, AccessibleName = "IDE disk" };
    private readonly ComboBox _direction = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 135, AccessibleName = "Direction" };
    private readonly ComboBox _period = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 161, AccessibleName = "Time span" };
    private readonly CheckBox _follow = new() { Text = "Follow latest", AutoSize = true, Checked = true, Margin = new(12, 6, 0, 0) };
    private readonly FlowLayoutPanel _legend = new() { Dock = DockStyle.Bottom, Height = 38, WrapContents = false };
    private readonly Label _scale = new() { AutoSize = true, Margin = new(10, 8, 0, 0) };
    private readonly Label _region = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _details = new() { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(64, 87, 113),
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
    private ForensicSample? _sample;
    private AtaHeatmap? _map;
    private int _selected = -1, _hover = -1;

    /// <summary>Creates the drive selector, activity filters, color key and read-only region details.</summary>
    internal DiskHeatPanel()
    {
        DoubleBuffered = ResizeRedraw = true;
        BackColor = Color.White;
        AccessibleName = "Disk heatmap in increasing sector order";
        _direction.Items.AddRange(["Reads & writes", "Reads only", "Writes only"]);
        _period.Items.AddRange(["Since monitoring", "Last 10 s (guest)"]);
        _direction.SelectedIndex = _period.SelectedIndex = 0;
        _bar.Controls.AddRange([_drive, _direction, _period, _follow]);
        foreach (var (color, caption) in new[] { (Read, "Read"), (Write, "Write"), (Both, "Both"), (Idle, "Idle") })
        {
            _legend.Controls.Add(new Panel { BackColor = color, Size = new(12, 12), Margin = new(3, 12, 4, 0) });
            _legend.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new(0, 8, 12, 0) });
        }
        _legend.Controls.Add(_scale);
        var info = new Panel { Dock = DockStyle.Bottom, Height = 64, Padding = new(10, 3, 10, 5),
            BackColor = Color.FromArgb(241, 245, 249) };
        info.Controls.AddRange([_details, _region]);
        Controls.AddRange([_bar, _legend, info]);
        _drive.SelectedIndexChanged += (_, _) => { _selected = _hover = -1; RefreshMap(); };
        _direction.SelectedIndexChanged += (_, _) => RefreshMap();
        _period.SelectedIndexChanged += (_, _) => RefreshMap();
        _follow.CheckedChanged += (_, _) => RefreshMap();
    }

    /// <summary>Formats the installed disk capacity and the maximum byte coverage of one cell.</summary>
    private static string SizeOf(long sectors) => sectors switch
    {
        >= 2097152 => $"{sectors / 2097152d:0.##} GiB",
        >= 2048 => $"{sectors / 2048d:0.##} MiB",
        >= 2 => $"{sectors / 2d:0.#} KiB",
        _ => "512 B"
    };

    /// <summary>Retains drive and selection during refreshes and discards both when the monitoring epoch changes.</summary>
    internal void Present(ForensicSample sample)
    {
        bool reset = _sample?.Epoch != sample.Epoch;
        _sample = sample;
        if (reset)
        {
            _map = null;
            _selected = _hover = -1;
            _drive.Items.Clear();
            foreach (var disk in sample.DiskMaps) _drive.Items.Add($"IDE {disk.Slot}   ·   {SizeOf(disk.SectorCount)}");
            _bar.Enabled = _drive.Items.Count > 0;
            _follow.Checked = true;
            if (_drive.Items.Count > 0) _drive.SelectedIndex = 0;
        }
        RefreshMap();
    }

    /// <summary>Pins the first LBA of a transfer opened from the disk activity list.</summary>
    internal void Locate(int slot, long lba)
    {
        if (_sample is null) return;
        int index = Array.FindIndex(_sample.DiskMaps, d => d.Slot == slot);
        if (index < 0) return;
        _drive.SelectedIndex = index;
        _direction.SelectedIndex = _period.SelectedIndex = 0;
        Pin(_sample.DiskMaps[index].CellAt(lba));
    }

    /// <summary>Follows the most recent matching transfer on the selected disk until a cell is pinned.</summary>
    private void RefreshMap()
    {
        int index = _drive.SelectedIndex;
        _map = _sample is not null && (uint)index < _sample.DiskMaps.Length ? _sample.DiskMaps[index] : null;
        if (_map is { } map)
        {
            if (_follow.Checked) _selected = LatestCell(map, _direction.SelectedIndex);
            if (_selected < 0) _selected = 0;
            string meaning = _period.SelectedIndex == 0 ? "more sectors" : "more recent";
            string unit = map.SectorsPerCell == 1 ? "1 sector" : $"{map.SectorsPerCell:N0} sectors";
            _scale.Text = $"{unit} per cell  ·  {SizeOf(map.SectorsPerCell)}     Brighter = {meaning}";
        }
        else _scale.Text = "";
        ShowRegion();
        Invalidate();
    }

    /// <summary>Uses the exact transfer order while available, then falls back to the disk's own timestamps.</summary>
    private int LatestCell(AtaHeatmap map, int direction)
    {
        foreach (var row in _sample!.Recent)
        {
            var transfer = row.Transfer;
            if (transfer.Slot == map.Slot && (direction == 0 || transfer.Write == (direction == 2)))
                return map.CellAt(transfer.Lba + transfer.Sectors - 1);
        }
        // A busy drive can evict every transfer for another drive from the shared activity list.
        ulong latest = 0;
        int index = 0;
        var cells = map.Cells.Span;
        for (int i = 0; i < cells.Length; i++)
        {
            ulong time = Math.Max(direction == 2 ? 0 : cells[i].LastRead, direction == 1 ? 0 : cells[i].LastWrite);
            if (time > latest) { latest = time; index = i; }
        }
        return index;
    }

    /// <summary>Displays lifetime totals and times for the hovered region or the current selection.</summary>
    private void ShowRegion()
    {
        int cell = _hover >= 0 ? _hover : _selected;
        if (_map is not { } map || (uint)cell >= map.Cells.Length)
        {
            _region.Text = "No IDE hard disks";
            _details.Text = "The map tracks completed hard disk reads and writes.";
            return;
        }
        var (first, last) = map.Range(cell);
        var activity = map.Cells.Span[cell];
        string range = first == last ? $"{first:N0}" : $"{first:N0} – {last:N0}";
        _region.Text = $"LBA {range}     ·     Sectors read  {activity.Reads:N0}     ·     Sectors written  {activity.Writes:N0}     ·     Since monitoring began";
        string read = activity.Reads == 0 ? "—" : $"{activity.LastRead / 1e9:N3} s";
        string write = activity.Writes == 0 ? "—" : $"{activity.LastWrite / 1e9:N3} s";
        _details.Text = $"Last read  {read}     ·     Last write  {write}     ·     " +
            (_follow.Checked ? "Click a cell to pin it." : "Use the arrow keys to move. Esc follows the latest transfer.");
    }

    /// <summary>Leaves follow mode without affecting the guest or the ongoing counters.</summary>
    private void Pin(int cell)
    {
        if (_map is null || (uint)cell >= _map.Cells.Length) return;
        _follow.Checked = false;
        _hover = -1;
        _selected = cell;
        Focus();
        ShowRegion();
        Invalidate();
    }

    /// <summary>Shares the exact grid geometry between drawing, pointer selection and keyboard navigation.</summary>
    private (Rectangle Bounds, int Columns, int Rows) LayoutGrid()
    {
        int count = _map?.Cells.Length ?? 0;
        int columns = Math.Max(1, Math.Min(count, (int)Math.Ceiling(Math.Sqrt(count * 2))));
        int rows = Math.Max(1, (count + columns - 1) / columns);
        return (new Rectangle(0, _bar.Bottom, Width, Math.Max(0, _legend.Top - _bar.Bottom)), columns, rows);
    }

    /// <summary>Excludes the unused tail of the last row from hit testing.</summary>
    private int CellAt(Point point)
    {
        var (area, columns, rows) = LayoutGrid();
        if (_map is null || !area.Contains(point)) return -1;
        int col = ((point.X + 1) * columns - 1) / area.Width;
        int row = ((point.Y - area.Top + 1) * rows - 1) / area.Height;
        int cell = row * columns + col;
        return cell < _map.Cells.Length ? cell : -1;
    }

    /// <summary>Previews the LBA range without changing the selection.</summary>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int cell = CellAt(e.Location);
        if (cell == _hover) return;
        _hover = cell;
        ShowRegion();
        Invalidate();
    }

    /// <summary>Returns to the pinned or most recent region after the pointer leaves.</summary>
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        ShowRegion();
        Invalidate();
    }

    /// <summary>Selects a physical region from the visible grid.</summary>
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) Pin(CellAt(e.Location));
    }

    /// <summary>Routes arrows to the map while it has keyboard focus.</summary>
    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Escape || base.IsInputKey(keyData);

    /// <summary>Steps through neighboring cells, or resumes following transfers on Escape.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) { _follow.Checked = true; return; }
        int delta = e.KeyCode switch
        {
            Keys.Left => -1, Keys.Right => 1, Keys.Up => -LayoutGrid().Columns, Keys.Down => LayoutGrid().Columns, _ => 0
        };
        if (delta != 0) Pin(_selected + delta);
    }

    /// <summary>Uses the direction of visible activity and either a logarithmic count or guest-time decay.</summary>
    private static Color CellColor(AtaHeatCell cell, int direction, bool recent, ulong now)
    {
        long reads = direction == 2 ? 0 : cell.Reads;
        long writes = direction == 1 ? 0 : cell.Writes;
        ulong readAge = now - Math.Min(now, cell.LastRead);
        ulong writeAge = now - Math.Min(now, cell.LastWrite);
        const ulong window = 10_000_000_000;
        if (recent && readAge >= window) reads = 0;
        if (recent && writeAge >= window) writes = 0;
        if (reads == 0 && writes == 0) return Idle;
        Color tint = reads == 0 ? Write : writes == 0 ? Read : Both;
        ulong age = reads == 0 ? writeAge : writes == 0 ? readAge : Math.Min(readAge, writeAge);
        double level = recent ? 1 - (double)age / window : Math.Min(1, BitOperations.Log2((ulong)(reads + writes)) / 12d);
        double strength = 0.48 + 0.52 * level;
        return Color.FromArgb((int)(Idle.R + strength * (tint.R - Idle.R)),
            (int)(Idle.G + strength * (tint.G - Idle.G)), (int)(Idle.B + strength * (tint.B - Idle.B)));
    }

    /// <summary>Draws the bounded grid with a single brush and outlines the pinned and previewed regions.</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var (area, columns, rows) = LayoutGrid();
        if (_map is null || area.Height == 0)
        {
            TextRenderer.DrawText(e.Graphics, "No IDE hard disks", Font, area, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        using var brush = new SolidBrush(Color.FromArgb(15, 27, 44));
        e.Graphics.FillRectangle(brush, area);
        var cells = _map.Cells.Span;
        int direction = _direction.SelectedIndex;
        bool recent = _period.SelectedIndex == 1;
        ulong now = _sample!.GuestTime;
        for (int i = 0; i < cells.Length; i++)
        {
            int x = i % columns, y = i / columns;
            int left = x * area.Width / columns, top = area.Top + y * area.Height / rows;
            int width = (x + 1) * area.Width / columns - left;
            int height = area.Top + (y + 1) * area.Height / rows - top;
            brush.Color = CellColor(cells[i], direction, recent, now);
            e.Graphics.FillRectangle(brush, left, top, Math.Max(1, width - 1), Math.Max(1, height - 1));
            if (i == _selected || i == _hover)
                e.Graphics.DrawRectangle(i == _hover ? Pens.Aquamarine : Pens.White, left, top, width - 1, height - 1);
        }
    }
}
