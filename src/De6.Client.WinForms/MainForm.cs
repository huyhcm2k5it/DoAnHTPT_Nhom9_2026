using De6.Client.Simulation;
using De6.Contracts;

namespace De6.Client.WinForms;

internal sealed class MainForm : Form
{
    private readonly BookingController _controller;
    private readonly SimulatedFaults? _faults;
    private readonly SeatTile[] _tiles = new SeatTile[10];
    private readonly Label _connection = new();
    private readonly Label _boardInfo = new();
    private readonly Label _selectedLabel = new();
    private readonly Label _status = new();
    private readonly Label _metrics = new();
    private readonly Button _hold = new();
    private readonly Button _confirm = new();
    private readonly Button _cancel = new();
    private readonly Button _refresh = new();
    private readonly Button _resolve = new();
    private readonly Button _export = new();
    private readonly Button _copyTicket = new();
    private readonly TextBox _ticketId = new();
    private readonly ListView _mine = new();
    private readonly ListView _pending = new();
    private readonly TextBox _trace = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
    private readonly System.Windows.Forms.Timer _countdownTimer = new() { Interval = 1000 };
    private readonly CancellationTokenSource _lifetime = new();
    private int _selectedSeat = 1;
    private int _renderedTrace = -1;
    private Guid? _shownTicketRequestId;
    private bool _renderingReservations;

    public MainForm(BookingController controller, SimulatedFaults? faults, bool demo)
    {
        _controller = controller;
        _faults = faults;
        Text = $"Bán vé tàu · Quầy C{controller.ClientId} · Owner {controller.OwnerId}";
        ClientSize = new Size(1120, 760);
        MinimumSize = new Size(1000, 700);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.SkyPale;
        Font = Theme.Body;

        TableLayoutPanel root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = demo ? 4 : 3 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        if (demo) root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.Controls.Add(BuildHeader(demo), 0, 0);
        int row = 1;
        if (demo) root.Controls.Add(BuildDemoBar(), 0, row++);
        root.Controls.Add(BuildBody(), 0, row++);
        root.Controls.Add(BuildStatusBar(), 0, row);
        Controls.Add(root);

        _controller.Changed += OnControllerChanged;
        _timer.Tick += async (_, _) => await OnTimerAsync();
        Load += async (_, _) => await RunAsync(() => _controller.StartAsync(_lifetime.Token));
        _countdownTimer.Tick += (_, _) => RenderCountdown();
        FormClosing += (_, _) => { _lifetime.Cancel(); _timer.Stop(); _countdownTimer.Stop(); _controller.Changed -= OnControllerChanged; };
        Render();
        _timer.Start();
        _countdownTimer.Start();
    }

    private Control BuildHeader(bool demo)
    {
        Panel header = new() { Dock = DockStyle.Fill, BackColor = Theme.Sky, Padding = new Padding(20, 10, 20, 8) };
        Label title = new() { Text = $"Quầy C{_controller.ClientId} · Owner {_controller.OwnerId}", ForeColor = Theme.White, Font = Theme.Title, AutoSize = true, Location = new Point(20, 8) };
        Label sub = new() { Text = "Bán vé tàu cao tốc · Chuyến 1 · 10 ghế", ForeColor = Theme.White, AutoSize = true, Location = new Point(22, 42) };
        _connection.ForeColor = Theme.White;
        _connection.AutoSize = true;
        _connection.Location = new Point(700, 6);
        _connection.SizeChanged += (_, _) => _connection.Left = header.ClientSize.Width - _connection.Width - 24;
        header.Controls.AddRange([title, sub, _connection]);
        Label? badge = null;
        if (demo)
        {
            badge = new Label { Text = " DEMO · CỤM GIẢ LẬP ", ForeColor = Theme.SkyDeep, BackColor = Theme.White, AutoSize = true, Font = Theme.Bold, Location = new Point(880, 50) };
            header.Controls.Add(badge);
        }
        header.Resize += (_, _) =>
        {
            _connection.Left = header.Width - _connection.Width - 24;
            if (badge is not null) badge.Left = header.Width - badge.Width - 24;
        };
        return header;
    }

    private Control BuildDemoBar()
    {
        FlowLayoutPanel bar = new() { Dock = DockStyle.Fill, BackColor = Theme.White, Padding = new Padding(16, 6, 16, 4), WrapContents = false };
        bar.Controls.Add(new Label { Text = "Tiêm lỗi (FAKE):", ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 8, 10, 0) });
        CheckBox down = new() { Text = "Mất mạng", AutoSize = true, ForeColor = Theme.Ink, Margin = new Padding(0, 6, 14, 0) };
        down.CheckedChanged += (_, _) => { if (_faults is not null) _faults.NetworkDown = down.Checked; };
        Button drop = new() { Text = "Rớt response lần sau", Width = 170 };
        Button cut = new() { Text = "Rớt response + cắt mạng", Width = 190 };
        Theme.StyleButton(drop, false); Theme.StyleButton(cut, false);
        drop.Height = 30; cut.Height = 30;
        drop.Click += (_, _) => { if (_faults is not null) _faults.DropNextResponse = true; SetStatus("Lệnh kế tiếp sẽ được cluster áp dụng nhưng response bị rớt.", false); };
        cut.Click += (_, _) => { if (_faults is not null) _faults.CutAfterNextApply = true; SetStatus("Lệnh kế tiếp: áp dụng, rớt response và cắt mạng. Bỏ chọn \"Mất mạng\" để tra lại kết quả.", false); };
        System.Windows.Forms.Timer sync = new() { Interval = 500 };
        sync.Tick += (_, _) => { if (_faults is not null && down.Checked != _faults.NetworkDown) down.Checked = _faults.NetworkDown; };
        sync.Start();
        bar.Controls.AddRange([down, drop, cut]);
        return bar;
    }

    private Control BuildBody()
    {
        TableLayoutPanel body = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(16, 12, 16, 8), BackColor = Theme.SkyPale };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        body.Controls.Add(BuildSeatCard(), 0, 0);
        body.Controls.Add(BuildRightColumn(), 1, 0);
        Control traceCard = BuildTraceCard();
        body.Controls.Add(traceCard, 0, 1);
        body.SetColumnSpan(traceCard, 2);
        return body;
    }

    private static Panel Card(string title, Control content, Control? headerRight = null)
    {
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.White, Padding = new Padding(14, 10, 14, 12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = title, Font = Theme.CardTitle, ForeColor = Theme.SkyDeep, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Bottom }, 0, 0);
        if (headerRight is not null) layout.Controls.Add(headerRight, 1, 0);
        content.Dock = DockStyle.Fill;
        layout.Controls.Add(content, 0, 1);
        layout.SetColumnSpan(content, 2);
        Panel frame = new() { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Theme.SkyBorder, Margin = new Padding(0, 0, 10, 10) };
        frame.Controls.Add(layout);
        return frame;
    }

    private Control BuildSeatCard()
    {
        TableLayoutPanel grid = new() { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, BackColor = Theme.White };
        for (int c = 0; c < 5; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        for (int r = 0; r < 2; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        for (int i = 0; i < 10; i++)
        {
            SeatTile tile = new() { Dock = DockStyle.Fill };
            int seat = i + 1;
            tile.Click += (_, _) => { _selectedSeat = seat; Render(); };
            _tiles[i] = tile;
            grid.Controls.Add(tile, i % 5, i / 5);
        }

        _boardInfo.AutoSize = true;
        _boardInfo.ForeColor = Theme.Muted;
        _selectedLabel.AutoSize = true;
        _selectedLabel.Font = Theme.Bold;
        _selectedLabel.ForeColor = Theme.Ink;
        _selectedLabel.Margin = new Padding(0, 10, 16, 0);
        _hold.Text = "Giữ ghế"; _confirm.Text = "Xác nhận mua (mô phỏng)"; _cancel.Text = "Hủy giữ"; _refresh.Text = "Làm mới";
        foreach (Button b in new[] { _hold, _confirm, _cancel, _refresh }) { b.Width = 130; b.Margin = new Padding(0, 4, 8, 0); }
        _hold.Width = _cancel.Width = _refresh.Width = 90;
        _confirm.Width = 195;
        Theme.StyleButton(_hold, true); Theme.StyleButton(_confirm, true); Theme.StyleButton(_cancel, false); Theme.StyleButton(_refresh, false);
        _hold.Click += async (_, _) => await RunAsync(() => _controller.SubmitAsync(BookingAction.Hold, _selectedSeat, _lifetime.Token));
        _confirm.Click += async (_, _) => await RunAsync(() => _controller.SubmitAsync(BookingAction.Confirm, _selectedSeat, _lifetime.Token));
        _cancel.Click += async (_, _) => await RunAsync(() => _controller.SubmitAsync(BookingAction.Cancel, _selectedSeat, _lifetime.Token));
        _refresh.Click += async (_, _) => await RunAsync(() => _controller.RefreshAsync(_lifetime.Token));

        FlowLayoutPanel actions = new() { Dock = DockStyle.Fill, WrapContents = true, BackColor = Theme.White };
        actions.Controls.AddRange([_selectedLabel, _hold, _confirm, _cancel, _refresh]);
        actions.SetFlowBreak(_cancel, true);
        Label legend = new()
        {
            Text = "Giữ ghế mới: 60 giây. Về 0 chờ server giải phóng · HELD khác: nền sọc · SOLD: xanh đậm · Nhãn cam: lệnh đang gửi/UNKNOWN (chưa xác nhận)",
            ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill
        };

        TableLayoutPanel content = new() { ColumnCount = 1, RowCount = 3, BackColor = Theme.White };
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        content.Controls.Add(grid, 0, 0);
        content.Controls.Add(actions, 0, 1);
        content.Controls.Add(legend, 0, 2);
        return Card("Sơ đồ 10 ghế", content, _boardInfo);
    }

    private Control BuildRightColumn()
    {
        ConfigureList(_mine, ("Ghế", 42), ("Reservation", 90), ("Trạng thái", 100), ("Mã vé", 280));
        _mine.ShowItemToolTips = true;
        _mine.SelectedIndexChanged += (_, _) => { if (!_renderingReservations) RenderSelectedTicket(); };
        _copyTicket.Text = "Sao chép mã vé";
        _copyTicket.Width = 120;
        _copyTicket.Height = 28;
        Theme.StyleButton(_copyTicket, false);
        _copyTicket.Click += (_, _) =>
        {
            if (SelectedTicket() is not { } ticket) return;
            try { Clipboard.SetText(ticket.ToString("D")); SetStatus($"Đã sao chép mã vé {ticket:D}", false); }
            catch (System.Runtime.InteropServices.ExternalException)
            { SetStatus("Clipboard đang bận; chọn mã vé bên dưới và nhấn Ctrl+C.", true); }
        };
        _ticketId.ReadOnly = true;
        _ticketId.Dock = DockStyle.Fill;
        _ticketId.Font = Theme.Mono;
        _ticketId.AccessibleName = "Mã vé đã phát hành";
        _ticketId.PlaceholderText = "Chọn vé đã xác nhận để xem và sao chép mã";
        TableLayoutPanel mineContent = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        mineContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mineContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        mineContent.Controls.Add(_mine, 0, 0);
        _mine.Dock = DockStyle.Fill;
        mineContent.Controls.Add(_ticketId, 0, 1);
        ConfigureList(_pending, ("Lệnh", 80), ("Ghế", 40), ("RequestId", 80), ("Trạng thái", 100), ("Chi tiết", 260));
        _resolve.Text = "Tra kết quả (GET_RESULT)";
        _resolve.Width = 190;
        Theme.StyleButton(_resolve, false);
        _resolve.Height = 28;
        _resolve.Click += async (_, _) => await RunAsync(() => _controller.ResolvePendingAsync(_lifetime.Token));

        TableLayoutPanel column = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.SkyPale };
        column.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        column.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        column.Controls.Add(Card("Giữ ghế và vé của quầy", mineContent, _copyTicket), 0, 0);
        column.Controls.Add(Card("Lệnh chờ kết quả (pending / UNKNOWN)", _pending, _resolve), 0, 1);
        return column;
    }

    private Control BuildTraceCard()
    {
        _trace.Multiline = true; _trace.ReadOnly = true; _trace.ScrollBars = ScrollBars.Vertical;
        _trace.Font = Theme.Mono; _trace.BackColor = Theme.SkyPale; _trace.ForeColor = Theme.Ink; _trace.BorderStyle = BorderStyle.None;
        _export.Text = "Xuất số liệu";
        _export.Width = 120;
        Theme.StyleButton(_export, false);
        _export.Height = 28;
        _export.Click += (_, _) =>
        {
            string? path = _controller.ExportEvidence();
            SetStatus(path is null ? "Chưa cấu hình thư mục evidence." : $"Đã xuất số liệu: {path}", false);
        };
        Panel card = Card("Trace (gửi · FINAL · UNKNOWN)", _trace, _export);
        card.Margin = new Padding(0, 0, 10, 0);
        return card;
    }

    private Control BuildStatusBar()
    {
        TableLayoutPanel bar = new() { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.White, Padding = new Padding(16, 0, 16, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        _status.Dock = DockStyle.Fill; _status.TextAlign = ContentAlignment.MiddleLeft; _status.ForeColor = Theme.Ink;
        _metrics.Dock = DockStyle.Fill; _metrics.TextAlign = ContentAlignment.MiddleRight; _metrics.ForeColor = Theme.Muted;
        bar.Controls.Add(_status, 0, 0);
        bar.Controls.Add(_metrics, 1, 0);
        return bar;
    }

    private static void ConfigureList(ListView list, params (string Name, int Width)[] columns)
    {
        list.View = View.Details; list.FullRowSelect = true; list.HideSelection = false; list.BorderStyle = BorderStyle.None;
        list.BackColor = Theme.White; list.ForeColor = Theme.Ink; list.Font = Theme.Body; list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        foreach ((string name, int width) in columns) list.Columns.Add(name, width);
    }

    private void OnControllerChanged()
    {
        try
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(Render));
        }
        catch (InvalidOperationException) { }
    }

    private async Task OnTimerAsync()
    {
        if (_controller.Busy || IsDisposed) return;
        bool unknown = _controller.Pending.Any(p => p.Phase is PendingPhase.Unknown or PendingPhase.StorageError);
        await RunAsync(() => unknown ? _controller.ResolvePendingAsync(_lifetime.Token) : _controller.RefreshAsync(_lifetime.Token), quiet: true);
    }

    private async Task RunAsync(Func<Task> action, bool quiet = false)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (IsDisposed) return;
            SetStatus($"Lỗi: {exception.Message}", true);
            if (!quiet) MessageBox.Show(this, exception.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (!IsDisposed) Render();
    }

    private void SetStatus(string text, bool error)
    {
        _status.Text = text;
        _status.ForeColor = error ? Theme.Danger : Theme.Ink;
    }

    private void Render()
    {
        if (IsDisposed) return;
        ClientNodeStatus? node = _controller.NodeStatus;
        _connection.Text = node is null
            ? "Chưa kết nối primary"
            : $"Primary S{node.NodeId} · epoch {node.Epoch} · stable {node.StableIndex} · lag {node.FollowerLag?.ToString() ?? "?"}\nHàng đợi {node.QueueDepth?.ToString() ?? "?"} · lượt đối soát {node.ReplicationRetryCount?.ToString() ?? "?"}";

        IReadOnlyList<SeatCell> cells = _controller.BuildCells();
        for (int i = 0; i < 10; i++) _tiles[i].Bind(cells[i], cells[i].SeatNo == _selectedSeat);

        if (_controller.Board is { } board && _controller.BoardReadUtc is { } read)
            _boardInfo.Text = _controller.BoardIsStale
                ? $"DỮ LIỆU CŨ (lần đọc cuối {read.ToLocalTime():HH:mm:ss}) · không dùng để xác nhận"
                : $"Snapshot Stable · applied {board.AppliedIndex} · {read.ToLocalTime():HH:mm:ss}";
        else
            _boardInfo.Text = _controller.BoardIsStale ? "Chưa đọc được sơ đồ" : "Đang tải sơ đồ…";
        _boardInfo.ForeColor = _controller.BoardIsStale ? Theme.Warn : Theme.Muted;

        SeatActions actions = _controller.GetActions(_selectedSeat);
        bool idle = !_controller.Busy;
        _selectedLabel.Text = $"Ghế {_selectedSeat}";
        _hold.Enabled = idle && actions.CanHold;
        _confirm.Enabled = idle && actions.CanConfirm;
        _cancel.Enabled = idle && actions.CanCancel;
        _refresh.Enabled = idle;

        Guid? selectedReservation = _mine.SelectedItems.Count > 0 && _mine.SelectedItems[0].Tag is ReservationReadRow selected
            ? selected.ReservationId : null;
        if (_controller.Last is { TicketId: { } latestTicket } latest && latest.RequestId != _shownTicketRequestId &&
            _controller.MyReservations.FirstOrDefault(r => r.TicketId == latestTicket) is { } sold)
        {
            selectedReservation = sold.ReservationId;
            _shownTicketRequestId = latest.RequestId;
        }
        selectedReservation ??= _controller.MyReservations.FirstOrDefault(r => r.TicketId.HasValue)?.ReservationId;
        _renderingReservations = true;
        _mine.BeginUpdate();
        try
        {
            _mine.Items.Clear();
            foreach (ReservationReadRow r in _controller.MyReservations.OrderByDescending(x => x.UpdatedIndex))
            {
                var item = new ListViewItem(new string[] { r.SeatNo.ToString(), r.ReservationId.ToString("N")[..8],
                    r.Status.ToString().ToUpperInvariant(), r.TicketId?.ToString("D") ?? "—" })
                {
                    Tag = r,
                    ToolTipText = $"Reservation: {r.ReservationId:D}" + (r.TicketId is { } ticket ? $"\nMã vé: {ticket:D}" : "")
                };
                _mine.Items.Add(item);
                item.Selected = r.ReservationId == selectedReservation;
            }
        }
        finally { _mine.EndUpdate(); _renderingReservations = false; }
        RenderSelectedTicket();

        IReadOnlyList<PendingItem> pending = _controller.Pending;
        _pending.BeginUpdate();
        _pending.Items.Clear();
        foreach (PendingItem p in pending)
        {
            ListViewItem item = new(new string[] { p.Action.ToString().ToUpperInvariant(), p.SeatNo.ToString(), p.ShortId, SeatTile.PendingLabel(p), p.Detail });
            item.ForeColor = p.Phase == PendingPhase.Rejected ? Theme.Danger : Theme.Warn;
            _pending.Items.Add(item);
        }
        _pending.EndUpdate();
        _resolve.Enabled = idle && pending.Any(p => p.Phase is PendingPhase.Unknown or PendingPhase.StorageError);

        if (_controller.LocalError is { } localError)
            SetStatus(localError, true);
        else if (_controller.Last is { } last)
            SetStatus(last.TicketId is { } ticket
                ? $"FINAL · ghế {last.SeatNo} · {last.Code} · vé {ticket:D}"
                : $"FINAL · ghế {last.SeatNo}: {last.Text} ({last.Code})", !last.Success);
        else if (pending.Count > 0)
            SetStatus($"{pending.Count} lệnh chưa có kết quả FINAL — chưa được tính là thành công.", false);

        ClientMetrics m = _controller.Metrics;
        _metrics.Text = $"Gửi {m.Sent} · FINAL {m.Final} · UNKNOWN {m.Unresolved} · xác định sau {m.ResolvedLater} · TB {m.AverageMs:F0} ms · p95 {m.P95Ms:F0} ms";

        IReadOnlyList<TraceEntry> trace = _controller.Trace;
        if (trace.Count != _renderedTrace)
        {
            _renderedTrace = trace.Count;
            _trace.Text = string.Join(Environment.NewLine, trace.TakeLast(200).Select(t => t.ToString()));
            _trace.SelectionStart = _trace.TextLength;
            _trace.ScrollToCaret();
        }
    }

    private Guid? SelectedTicket() => _mine.SelectedItems.Count > 0 &&
        _mine.SelectedItems[0].Tag is ReservationReadRow { Status: ReservationStatus.Confirmed, TicketId: { } ticket }
            ? ticket : null;

    private void RenderCountdown()
    {
        if (IsDisposed) return;
        var cells = _controller.BuildCells();
        for (int i = 0; i < _tiles.Length; i++) _tiles[i].Bind(cells[i], cells[i].SeatNo == _selectedSeat);
        _confirm.Enabled = !_controller.Busy && _controller.GetActions(_selectedSeat).CanConfirm;
    }

    private void RenderSelectedTicket()
    {
        Guid? ticket = SelectedTicket();
        string text = ticket?.ToString("D") ?? "";
        if (_ticketId.Text != text) _ticketId.Text = text;
        _copyTicket.Enabled = ticket.HasValue;
    }
}
