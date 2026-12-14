// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Nils Kopal
using DOSEmulator.Runtime;

namespace DOSEmulator;

internal sealed partial class ForensicsForm
{
    private readonly DataGridView _timeline = Grid("Guest time", "Source", "Category", "Event", "Details");
    private readonly TextBox _findEvent = new() { PlaceholderText = "Filter events, paths or programs", Width = 260 };
    private readonly ComboBox _category = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 125 };
    private readonly CheckBox _freeze = new() { Text = "Freeze view", AutoSize = true, Margin = new(12, 6, 8, 0) };
    private readonly Label _eventCount = new() { AutoSize = true, Margin = new(12, 7, 0, 0) };
    private readonly DataGridView _catalog = Grid("IDE", "FAT path", "Type", "Bytes", "First cluster", "Last write");
    private readonly TextBox _findFile = new() { PlaceholderText = "Filename or directory", Width = 240 };
    private readonly Label _indexStatus = new() { AutoSize = true, Margin = new(10, 7, 0, 0) };
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, ItemHeight = 28, BorderStyle = BorderStyle.None };
    private readonly DataGridView _modules = Grid("Module", "Virtual base", "Guest path");
    private readonly Label _moduleStatus = new() { Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.MiddleLeft };
    private readonly RamPanel _memory = new() { Dock = DockStyle.Fill };
    private ForensicEvent[] _visibleEvents = [];
    private ForensicEvent[]? _frozen;
    private FatEntry[] _visibleFiles = [];
    private long _cleared;

    /// <summary>Communicates a page request to the owner without exposing a control on the emulator thread.</summary>
    internal int RequestedPage => _memory.RequestedPage;

    /// <summary>Creates the event and volume filters, owner tree, module list and physical page browser.</summary>
    private void BuildAnalysisTabs()
    {
        var events = AddTab("Timeline", _timeline);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, WrapContents = false };
        _category.Items.AddRange(["All events", "System", "Process", "Module", "Handle", "File", "Disk"]);
        _category.SelectedIndex = 0;
        var clear = new Button { Text = "Clear view", AutoSize = true, Margin = new(0, 1, 0, 0) };
        toolbar.Controls.AddRange([_category, _findEvent, _freeze, clear, _eventCount]);
        events.Controls.Add(toolbar);
        _timeline.Columns[3].FillWeight = 135;
        _timeline.Columns[4].FillWeight = 420;
        _timeline.VirtualMode = true;
        _timeline.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= _visibleEvents.Length) return;
            var item = _visibleEvents[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => $"{item.Time / 1e9:N3} s", 1 => item.Source, 2 => item.Category,
                3 => item.Action, _ => item.Detail
            };
        };
        _category.SelectedIndexChanged += (_, _) => FilterEvents();
        _findEvent.TextChanged += (_, _) => FilterEvents();
        _freeze.CheckedChanged += (_, _) => { _frozen = _freeze.Checked ? _sample?.Events ?? [] : null; FilterEvents(); };
        clear.Click += (_, _) =>
        {
            _cleared = _sample?.Events.MaxBy(e => e.Sequence)?.Sequence ?? 0;
            _freeze.Checked = false;
            FilterEvents();
        };
        var files = AddTab("FAT files", _catalog);
        var fileBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, WrapContents = false };
        fileBar.Controls.AddRange([_findFile, _indexStatus]);
        files.Controls.Add(fileBar);
        _catalog.Columns[0].FillWeight = 48;
        _catalog.Columns[1].FillWeight = 360;
        _catalog.Columns[2].FillWeight = 75;
        _catalog.Columns[5].FillWeight = 180;
        _catalog.VirtualMode = true;
        _catalog.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= _visibleFiles.Length) return;
            var item = _visibleFiles[e.RowIndex];
            uint stamp = item.Modified;
            e.Value = e.ColumnIndex switch
            {
                0 => item.Slot, 1 => item.Path, 2 => item.Directory ? "Folder" : "File",
                3 => item.Directory ? "—" : $"{item.Size:N0}", 4 => item.Cluster,
                _ => stamp == 0 ? "—" : $"{1980 + (stamp >> 25)}-{(stamp >> 21) & 15:D2}-{(stamp >> 16) & 31:D2}  {(stamp >> 11) & 31:D2}:{(stamp >> 5) & 63:D2}:{2 * (stamp & 31):D2}"
            };
        };
        _findFile.TextChanged += (_, _) => FilterFiles();
        _catalog.CellDoubleClick += (_, e) =>
        {
            if ((uint)e.RowIndex >= _visibleFiles.Length) return;
            _freeze.Checked = false;
            _category.SelectedIndex = 0;
            _findEvent.Text = _visibleFiles[e.RowIndex].Path;
            _tabs.SelectedTab = events;
        };
        var split = new SplitContainer { Dock = DockStyle.Fill, Width = 860, SplitterDistance = 270, SplitterWidth = 6 };
        split.Panel1.Controls.Add(_tree);
        split.Panel2.Controls.Add(_modules);
        split.Panel2.Controls.Add(_moduleStatus);
        _modules.Columns[2].FillWeight = 240;
        _tree.AfterSelect += (_, _) => ShowModules();
        AddTab("Tree & DLLs", split);
        AddTab("RAM", _memory);
    }

    /// <summary>Updates only changed sources. A reset also discards a frozen view of the former machine.</summary>
    private void PresentAnalysis(ForensicSample sample, ForensicSample? previous)
    {
        if (previous?.Epoch != sample.Epoch)
        {
            _cleared = 0;
            _frozen = null;
            _freeze.Checked = false;
            _search.Clear();
            _memory.ResetView();
            previous = null;
        }
        if (_frozen is null && previous?.Events != sample.Events) FilterEvents();
        if (previous?.Files != sample.Files) FilterFiles();
        _indexStatus.Text = sample.FileStatus;
        if (previous is null || !previous.Guest.Processes.SequenceEqual(sample.Guest.Processes)) RebuildTree();
        else if (!previous.Guest.Modules.SequenceEqual(sample.Guest.Modules) ||
            previous.Guest.ModulesComplete != sample.Guest.ModulesComplete) ShowModules();
        _memory.Present(sample.Memory);
    }

    /// <summary>Applies search and category to live or frozen entries, without pausing emulation.</summary>
    private void FilterEvents()
    {
        string query = _findEvent.Text.Trim();
        _visibleEvents = (_frozen ?? _sample?.Events ?? []).Where(e => e.Sequence > _cleared &&
            (_category.SelectedIndex == 0 || _category.Text == e.Category) &&
            (query.Length == 0 || e.Detail.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Action.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        _timeline.RowCount = _visibleEvents.Length;
        _timeline.Invalidate();
        _eventCount.Text = $"{_visibleEvents.Length:N0} events";
    }

    /// <summary>Filters the current index without enumerating any host directory or reading file contents.</summary>
    private void FilterFiles()
    {
        string query = _findFile.Text.Trim();
        var files = _sample?.Files ?? [];
        _visibleFiles = query.Length == 0 ? files :
            files.Where(e => e.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _catalog.RowCount = _visibleFiles.Length;
        _catalog.Invalidate();
    }

    /// <summary>Reconstructs parent links while leaving orphan and circular references as independent roots.</summary>
    private void RebuildTree()
    {
        var programs = _sample!.Guest.Processes;
        var parents = programs.ToDictionary(p => p.Address, p => p.Parent);
        var nodes = programs.ToDictionary(p => p.Address, p =>
            new TreeNode($"{p.Name}   [{Address(p.Address)}]") { Tag = p.Address });
        uint selected = _tree.SelectedNode?.Tag is uint id ? id : 0;
        _tree.BeginUpdate();
        try
        {
            _tree.Nodes.Clear();
            foreach (var p in programs)
            {
                uint next = p.Parent;
                var seen = new HashSet<uint> { p.Address };
                bool cycle = false;
                while (parents.TryGetValue(next, out uint parent))
                {
                    if (!seen.Add(next)) { cycle = true; break; }
                    if (parent == next) break;
                    next = parent;
                }
                var children = !cycle && nodes.TryGetValue(p.Parent, out var owner) ? owner.Nodes : _tree.Nodes;
                children.Add(nodes[p.Address]);
            }
            _tree.ExpandAll();
            _tree.SelectedNode = nodes.GetValueOrDefault(selected) ?? _tree.Nodes.Cast<TreeNode>().FirstOrDefault();
        }
        finally { _tree.EndUpdate(); }
        ShowModules();
    }

    /// <summary>Shows only module references owned by the selected process.</summary>
    private void ShowModules()
    {
        var guest = _sample!.Guest;
        uint owner = _tree.SelectedNode?.Tag is uint address ? address : 0;
        var selected = guest.Processes.FirstOrDefault(p => p.Address == owner);
        var images = guest.Modules.Where(m => m.Owner == owner).OrderBy(m => m.Base).ToArray();
        _moduleStatus.Text = selected is null ? "Waiting for a resident program" :
            selected.ResidentBytes.HasValue ? $"{selected.Name}  ·  DOS program, no Win32 module list" :
            $"{selected.Name}  ·  {images.Length} modules  ·  {selected.Threads} threads" +
                (guest.ModulesComplete ? "" : "  ·  Partial module tables");
        UpdateRows(_modules, images.Select(m => new object[] { Path.GetFileName(m.Path), Address(m.Base), m.Path }));
    }
}
