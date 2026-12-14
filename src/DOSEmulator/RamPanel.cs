// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Globalization;
using DOSEmulator.Runtime;

namespace DOSEmulator;

/// <summary>Physical RAM overview with an addressable read-only hex and ASCII page.</summary>
internal sealed class RamPanel : UserControl
{
    private readonly PageMap _map = new() { Dock = DockStyle.Fill };
    private readonly TextBox _address = new() { Width = 102, Text = "00000000", MaxLength = 10 };
    private readonly Label _summary = new() { Dock = DockStyle.Top, Height = 38, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _position = new() { Dock = DockStyle.Bottom, Height = 42, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Font _mono = new("Consolas", 9);
    private readonly DataGridView _hex = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, VirtualMode = true, BackgroundColor = Color.White,
        RowHeadersVisible = false, MultiSelect = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.None,
        GridColor = Color.Gainsboro, ColumnHeadersHeight = 28
    };
    private RamView? _view;
    private int _selected;
    private bool _jump;

    /// <summary>Requests a single aligned page at a time from the emulation owner.</summary>
    internal int RequestedPage => _selected & -RamView.PageSize;

    /// <summary>Creates the heatmap, address bar, and virtualized byte view.</summary>
    internal RamPanel()
    {
        BackColor = Color.White;
        var body = new SplitContainer
        {
            Dock = DockStyle.Fill, Width = 880, SplitterDistance = 303, FixedPanel = FixedPanel.Panel2,
            SplitterWidth = 8, Panel1MinSize = 130, Panel2MinSize = 505
        };
        Controls.Add(body);
        body.Panel1.Controls.Add(_map);
        body.Panel1.Controls.Add(_summary);
        body.Panel1.Controls.Add(_position);
        var legend = new Label
        {
            Dock = DockStyle.Bottom, Height = 62,
            Text = "4 KiB per cell  ·  Physical addresses\nOrange = changed   Blue = cooling\nDark = unchanged   Gray = video / ROM",
            TextAlign = ContentAlignment.MiddleLeft
        };
        body.Panel1.Controls.Add(legend);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false };
        var go = new Button { Text = "Go", Width = 52, Height = 28, Margin = new(3, 1, 10, 0) };
        var prev = new Button { Text = "‹ Page", Width = 70, Height = 28, Margin = new(3, 1, 0, 0) };
        var next = new Button { Text = "Page ›", Width = 70, Height = 28, Margin = new(3, 1, 0, 0) };
        bar.Controls.AddRange([new Label { Text = "Address (hex)", AutoSize = true, Margin = new(0, 6, 4, 0) },
            _address, go, prev, next]);
        body.Panel2.Controls.Add(_hex);
        body.Panel2.Controls.Add(bar);
        _hex.Font = _mono;
        _hex.RowTemplate.Height = 21;
        _hex.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(242, 246, 250);
        _hex.DefaultCellStyle.SelectionBackColor = Color.FromArgb(205, 232, 249);
        _hex.DefaultCellStyle.SelectionForeColor = Color.Black;
        _hex.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        foreach (var (title, width) in new[] { ("Physical", 72), ("Hex bytes", 346), ("ASCII", 124) })
            _hex.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, FillWeight = width,
                MinimumWidth = width, SortMode = DataGridViewColumnSortMode.NotSortable });
        _hex.CellValueNeeded += (_, e) =>
        {
            if (_view is not { Bytes.Length: RamView.PageSize } view || e.RowIndex is < 0 or >= 256) return;
            int offset = e.RowIndex * 16;
            if (e.ColumnIndex == 0) { e.Value = $"{view.Address + offset:X8}"; return; }
            var row = view.Bytes.AsSpan(offset, 16);
            if (e.ColumnIndex == 1) { e.Value = BitConverter.ToString(view.Bytes, offset, 16).Replace('-', ' '); return; }
            Span<char> ascii = stackalloc char[16];
            for (int i = 0; i < row.Length; i++) ascii[i] = row[i] is >= 32 and <= 126 ? (char)row[i] : '.';
            e.Value = new string(ascii);
        };
        go.Click += (_, _) => Jump();
        _address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Jump(); } };
        prev.Click += (_, _) => SelectAddress(RequestedPage - RamView.PageSize);
        next.Click += (_, _) => SelectAddress(RequestedPage + RamView.PageSize);
        _map.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) SelectAddress(_map.At(e.Location)); };
        _map.MouseMove += (_, e) => ShowPosition(_map.At(e.Location));
        _map.MouseLeave += (_, _) => ShowPosition(RequestedPage);
    }

    /// <summary>Clears the previous machine's address selection and visible bytes.</summary>
    internal void ResetView()
    {
        _selected = 0;
        _view = null;
        _jump = true;
        _address.Text = "00000000";
        _hex.RowCount = 0;
    }

    /// <summary>Validates an optional 0x-prefixed byte address.</summary>
    private void Jump()
    {
        string value = _address.Text.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        if (int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int requested) &&
            requested >= 0 && requested < (_view?.Heat.Length ?? 0) * RamView.PageSize) SelectAddress(requested);
        else { _address.BackColor = Color.MistyRose; _position.Text = "Address outside physical RAM"; }
    }

    /// <summary>Queues a page change, clearing stale hex rows while the new page is in flight.</summary>
    private void SelectAddress(int address)
    {
        if (_view is not { Heat.Length: > 0 } view) return;
        _selected = Math.Clamp(address, 0, (view.Heat.Length - 1) * RamView.PageSize + 4095);
        _address.Text = $"{_selected:X8}";
        _address.BackColor = Color.White;
        _jump = true;
        Present(view);
    }

    /// <summary>Labels the hovered or selected page using its physical byte range.</summary>
    private void ShowPosition(int address)
    {
        if (_view is not { Heat.Length: > 0 } view || address < 0 || address / 4096 >= view.Heat.Length) return;
        bool hole = view.Heat[address / 4096] == RamView.Unavailable;
        _position.Text = $"{address:X8} – {address + 4095:X8}" + (hole ? "\nVideo / ROM excluded" : "");
    }

    /// <summary>Refreshes page colors and visible bytes independently of scrolling.</summary>
    internal void Present(RamView view)
    {
        _view = view;
        _summary.Text = view.Sweeps < 1 ? "Building RAM baseline…" :
            $"{view.Heat.Count(v => v is > 0 and <= RamView.Changed):N0} recently changed pages";
        _map.SetView(view.Heat, RequestedPage / 4096);
        if (!_map.ClientRectangle.Contains(_map.PointToClient(Cursor.Position))) ShowPosition(RequestedPage);
        _hex.RowCount = view.Address == RequestedPage ? view.Bytes.Length / 16 : 0;
        _hex.Invalidate();
        if (_jump && _hex.RowCount != 0)
        {
            _jump = false;
            int row = (_selected & 4095) / 16;
            _hex.CurrentCell = _hex[0, row];
            _hex.FirstDisplayedScrollingRowIndex = row;
        }
    }

    /// <summary>Releases the owned hex font.</summary>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _mono.Dispose();
    }

    /// <summary>Pixel map of page checksums, drawn with nearest-neighbor sampling and an explicit selection border.</summary>
    private sealed class PageMap : Control
    {
        private static readonly int[] Colors = [unchecked((int)0xff182940), unchecked((int)0xff285579),
            unchecked((int)0xff387ca7), unchecked((int)0xff469cca), unchecked((int)0xff54c9dd),
            unchecked((int)0xffffbb56), unchecked((int)0xffff7039)];
        private int _selected, _columns, _count;
        private Bitmap? _bitmap;
        private int[] _pixels = [];

        /// <summary>Enables buffered redraw during live changes and resizes.</summary>
        internal PageMap() { DoubleBuffered = true; ResizeRedraw = true; }

        /// <summary>Converts a map coordinate into a physical page start.</summary>
        internal int At(Point p)
        {
            if (_bitmap is null || !ClientRectangle.Contains(p)) return -1;
            int i = p.Y * _bitmap.Height / Height * _columns + p.X * _columns / Width;
            return i < _count ? i * 4096 : -1;
        }

        /// <summary>Copies colors to a compact bitmap at one pixel per physical page.</summary>
        internal void SetView(byte[] heat, int selected)
        {
            if (_count != heat.Length)
            {
                _bitmap?.Dispose();
                _count = heat.Length;
                _columns = _count <= 4096 ? 64 : _count <= 16384 ? 128 : 256;
                _bitmap = _count == 0 ? null : new Bitmap(_columns, (_count + _columns - 1) / _columns, PixelFormat.Format32bppArgb);
                _pixels = new int[_bitmap is null ? 0 : _columns * _bitmap.Height];
            }
            _selected = selected;
            if (_bitmap is not null)
            {
                for (int i = 0; i < _count; i++)
                    _pixels[i] = heat[i] == RamView.Unavailable ? Color.SlateGray.ToArgb() : Colors[heat[i]];
                var data = _bitmap.LockBits(new Rectangle(Point.Empty, _bitmap.Size), ImageLockMode.WriteOnly, _bitmap.PixelFormat);
                try { Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length); }
                finally { _bitmap.UnlockBits(data); }
            }
            Invalidate();
        }

        /// <summary>Renders an address grid using the same ordering as hit testing.</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            if (_bitmap is null) return;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(_bitmap, ClientRectangle);
            int x = _selected % _columns * Width / _columns, y = _selected / _columns * Height / _bitmap.Height;
            e.Graphics.DrawRectangle(Pens.White, x, y, Math.Max(2, Width / _columns), Math.Max(2, Height / _bitmap.Height));
        }

        /// <summary>Releases the per-machine bitmap when the viewer closes.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) _bitmap?.Dispose();
            base.Dispose(disposing);
        }
    }
}
