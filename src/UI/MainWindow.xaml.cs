using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using static FastClip.Win32;

namespace FastClip.UI;

public sealed partial class MainWindow : Window
{
    const int W = 450, H = 730, MinW = 390, MinH = 360;
    readonly string _dir;
    readonly Worker _db, _find, _pics;
    readonly nint _hwnd; static nint _msg; static MainWindow _self = null!;

    // что показано: номера по возрастанию (новые в конце) или найденное по убыванию
    List<long> _base = []; List<long>? _hits;
    Filter _filter; string _query = ""; CancellationTokenSource _search = new();
    readonly Dictionary<long, ClipRow> _cache = [];
    readonly Dictionary<long, BitmapImage> _thumbs = []; readonly Queue<long> _thumbAge = new();
    Dictionary<int, AppInfo> _apps = [];
    long _selected; int _selIndex; bool _ctrl, _visible; nint _target; long[] _undo = []; bool _undoHint; string _status = "", _shownNote = "";
    int _previewGen; bool _look;
    bool Tiles => _filter.Kind == ClipKind.Image;

    int Count => _hits?.Count ?? _base.Count;
    long IdAt(int i) => _hits is { } h ? h[i] : _base[_base.Count - 1 - i];
    readonly Button[] _kinds;

    /// <summary>Кисть текущей темы. Берётся со скрытых элементов: приводить ресурсы WinRT к типам под NativeAOT ненадёжно.</summary>
    Brush Res(string k) => (k switch { "Surface" => P1, "Chip" => P2, "Selected" => P3, "Ink" => P4, "Ink2" => P5, _ => P6 }).Background;

    public MainWindow(string dir)
    {
        _self = this; _dir = dir; _db = new(dir, "rows"); _find = new(dir, "search"); _pics = new(dir, "thumbs");
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var pr = OverlappedPresenter.Create();
        pr.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(pr);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) => { e.Cancel = true; Park(); };
        int one = 1; DwmSetWindowAttribute(_hwnd, 3 /* TRANSITIONS_FORCEDISABLED */, one, 4);
        Cloak(true);
        AppWindow.MoveAndResize(new(-32000, -32000, W, H));
        MakeMessageWindow();

        Rows.Fill = FillItem; Rows.Scrolled += () => { SyncBar(); SayBubble(); NeedRows(); };
        Bar.Scroll += (_, e) =>
        {
            Rows.DragTo(Rows.MaxFirst - e.NewValue); // список растёт вверх, а полоса считает сверху
            bool drag = e.ScrollEventType == Microsoft.UI.Xaml.Controls.Primitives.ScrollEventType.ThumbTrack;
            Bubble.Visibility = drag && Count > 0 ? Visibility.Visible : Visibility.Collapsed; SayBubble();
        };
        BackBar.Click += (_, _) => { GoBack(); Query.Focus(FocusState.Programmatic); };
        Hook(); Caption();
        Rows.SizeChanged += (_, _) => { if (Tiles && TileColumns != Rows.Columns) DispatcherQueue.TryEnqueue(() => { if (!Tiles) return; int sel = _selIndex; UseLayout(); Rows.Update(Count, 0); Select(sel); }); };
        Eye.Click += (_, _) => ToggleLook();
        Rows.RightTapped += (_, e) => { int i = Rows.IndexAt(e.GetPosition(Rows)); if (i >= 0) RowMenu(e.GetPosition(Rows)); };
        Rows.PointerWheelChanged += (_, e) => { Wheel(e.GetCurrentPoint(Rows).Properties.MouseWheelDelta); e.Handled = true; };
        Rows.PointerPressed += (_, e) =>
        {
            var at = e.GetCurrentPoint(Rows); int i = Rows.IndexAt(at.Position);
            if (i >= 0 && !(at.Properties.IsRightButtonPressed && _marks.Contains(IdAt(i))))
                if (GetAsyncKeyState(0x10) < 0) Extend(i); else if (GetAsyncKeyState(0x11) < 0) Toggle(i); else Select(i);
            Query.Focus(FocusState.Programmatic);
        };
        ByApp.Click += (_, _) => AppsMenu(); ByDate.Click += (_, _) => Run(PickDate);
        ManyPaste.Click += (_, _) => Run(() => Paste(false)); ManyPin.Click += (_, _) => PinCurrent(); ManyDelete.Click += (_, _) => DeleteCurrent();
        Rows.DoubleTapped += (_, e) => { if (Rows.IndexAt(e.GetPosition(Rows)) >= 0) Run(() => Paste(false)); };
        Query.TextChanged += (_, _) => Run(() => Find(Query.Text));
        Root.PreviewKeyDown += Keys; Root.PreviewKeyUp += (_, e) => { if (e.Key == VirtualKey.Control && _ctrl) { _ctrl = false; Rows.Refresh(); } };
        OpenIt.Click += (_, _) => Run(OpenCurrent);
        Gear.Click += (_, _) => ToggleOptions();
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated && _visible && !Shots) Park(); };
        Root.ActualThemeChanged += (_, _) => { PaintKinds(); Rows.Refresh(); Caption(); };
        _kinds = [K0, K1, K2, K3, K4, K5];
        for (int i = 0; i < _kinds.Length; i++)
        {
            var (name, f) = KindList[i]; _kinds[i].Content = name;
            _kinds[i].Click += (_, _) => { SetFilter(f with { App = _filter.App }); Query.Focus(FocusState.Programmatic); };
        }
        UseLayout(); PaintKinds();
        AppWindow.Show(false); // показано для XAML, но скрыто DWM и лежит за экраном
        Run(Start);
    }

    static readonly (string, Filter)[] KindList = [("Все", default), ("Текст", new(ClipKind.Text)), ("Ссылки", new(ClipKind.Link)), ("Фото", new(ClipKind.Image)), ("Файлы", new(ClipKind.Files)), ("★", new(Pinned: true))];

    /// <summary>Все обработчики идут через одно место: исключение попадает в журнал и на экран, а не роняет окно.</summary>
    async void Run(Func<Task> f) { try { await f(); } catch (Exception e) { Log.Write("действие: " + e); Note("Ошибка: " + e.Message); } }

    async Task Start()
    {
        await Reload();
        await Status();
        _place = Parse(_set["window"]); _max = _set["window"].EndsWith(",1"); SetLook(_set["preview"] == "1");
        nint agent = Ipc.Agent(_dir);
        if (Bench) { await BenchScroll(); return; }
        if (agent != 0) PostMessageW(agent, Ipc.UiReady, 0, _msg);
        if (Shots) await TakeShots();
    }

    // ---------- данные ----------

    async Task Reload()
    {
        var f = _filter;
        var (ids, apps, rows) = await _db.Run(s => { var all = new List<long>(s.Ids(f)); return (all, s.Apps().ToDictionary(a => a.Id), Some(s, all, 0)); });
        if (f != _filter) return;
        _base = ids; _apps = apps; _cache.Clear(); foreach (var r in rows) _cache[r.Id] = r;
        SayCount();
        if (_query.Length > 0) await Find(_query, true); else ShowList(true);
    }

    void SayCount()
    {
        string n = Say.Count(_base.Count, "записи", "записях", "записях");
        ByAppIcon.Foreground = Res(_filter.App != 0 || _filter.Deleted ? "Mark" : "Ink2");
        Query.PlaceholderText = _filter.Deleted ? $"Удалённые за 30 дней: {_base.Count.ToString("N0", Say.Ru)}" : _filter.App != 0 && _apps.TryGetValue(_filter.App, out var a) ? $"Поиск в «{a.Name}», {Say.Count(_base.Count, "запись", "записи", "записей")}" : $"Поиск в {n}";
    }

    void ShowList(bool top)
    {
        Empty.Visibility = Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = Count > 0 ? "" : _query.Length > 0 ? "Ничего не найдено" : _filter == default ? "Здесь появится всё, что вы скопируете.\nСкопируйте что-нибудь, чтобы проверить" : "Таких записей пока нет";
        Rows.Update(Count, top ? 0 : Rows.FirstRow);
        if (Count > 0) Select(top ? 0 : Math.Min(_selIndex, Count - 1)); else { _selected = 0; ShowPreview(null); }
    }

    async Task Find(string q, bool force = false)
    {
        q = q.Trim();
        if (q == _query && !force) return;
        _query = q; _search.Cancel(); var stop = _search = new(); DropBack(); _whole = false;
        if (q.Length == 0) { _hits = null; ShowList(true); return; }
        await Search(q, stop.Token); if (!stop.IsCancellationRequested) _whole = true;
        if (_hits is { Count: 0 } && !stop.IsCancellationRequested && Layout.Swap(q) is { } other && other != q)
        {
            await Search(other, stop.Token);
            if (_hits is { Count: > 0 } && !stop.IsCancellationRequested) Note($"Показано по запросу «{other}»: похоже, была другая раскладка");
        }
    }

    async Task Search(string q, CancellationToken stop)
    {
        long[] scope = [.. _base]; bool first = true;
        await _find.Run(s =>
        {
            if (stop.IsCancellationRequested) return 0;
            s.Search(q, scope, part => DispatcherQueue.TryEnqueue(() =>
            {
                if (stop.IsCancellationRequested) return;
                if (first) { first = false; _hits = part; ShowList(true); } else { _hits!.AddRange(part); Rows.Update(Count, Rows.FirstRow); Foot.Text = Hint(); }
            }), stop);
            return 0;
        });
        if (first && !stop.IsCancellationRequested) { _hits = []; ShowList(true); }
        if (!stop.IsCancellationRequested) Foot.Text = Hint();
    }

    void SetFilter(Filter f) { DropBack(); _filter = f; _hits = null; UseLayout(); PaintKinds(); Run(Reload); }
    void PaintKinds()
    {
        for (int i = 0; i < KindList.Length; i++)
        {
            var b = _kinds[i]; bool on = KindList[i].Item2 == _filter with { App = 0 };
            if (on) { b.Background = Res("Chip"); b.Foreground = Res("Ink"); } else { b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.ForegroundProperty); }
        }
    }
    int TileColumns => Math.Max(2, (int)(Math.Max(300, Rows.ActualWidth) / 130));
    void UseLayout() { if (Tiles) Rows.Setup(98, TileColumns, () => new TileView(NearClick)); else Rows.Setup(30, 1, () => new RowView(NearClick)); }

    void FillItem(FrameworkElement e, int i)
    {
        long id = IdAt(i); _cache.TryGetValue(id, out var r);
        if (r is null) NeedRows();
        bool sel = id == _selected; var thumb = r is { ImageBlob: not 0 } ? Thumb(r.ImageBlob) : null;
        int n = Rows.Moving ? 100 : i - Rows.FirstRow * Rows.Columns + 1; string num = n < 10 ? n.ToString() : ""; // на ходу строки едут вместе с номерами, пересчёт после остановки
        bool mark = _marks.Contains(id);
        if (e is TileView t) { t.Fill(r, Res(sel || mark ? "Mark" : "Surface"), thumb, _ctrl ? num : ""); return; }
        string when = "", day = ""; bool edge = false;
        if (r is not null)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(r.Time).LocalDateTime; when = at.ToString("HH:mm");
            // подпись дня — у самой свежей его записи и у нижней строки; линия отделяет соседние дни
            edge = i > 0 && _cache.TryGetValue(IdAt(i - 1), out var newer) && DateTimeOffset.FromUnixTimeMilliseconds(newer.Time).LocalDateTime.Date != at.Date;
            if (edge || n == 1) day = Say.Day(at);
            edge &= n > 1;
        }
        ((RowView)e).Fill(r, when, day, edge, sel || mark ? Res("Selected") : null, sel || !mark ? 1 : 0.62, thumb, num, Res(_ctrl ? "Mark" : "Ink2"), CanNear);
    }

    static List<ClipRow> Some(Store s, List<long> ids, int at) { var l = new List<ClipRow>(); for (int i = at; i < Math.Min(ids.Count, at + 60); i++) if (s.Row(ids[ids.Count - 1 - i]) is { } r) l.Add(r); return l; }

    /// <summary>Номера записей на экране и ещё столько-то с каждой стороны.</summary>
    IEnumerable<long> Around(int more)
    {
        int a = Rows.FirstRow * Rows.Columns, b = a + (Rows.VisibleRows + 1) * Rows.Columns;
        for (int i = Math.Max(0, a - more); i < Math.Min(Count, b + more); i++) yield return IdAt(i);
    }

    // Строки подгружаются заранее. В работе всегда одна пачка, и собирается она в последний момент: при быстрой прокрутке проехавшие места не читаются
    bool _rowsBusy; readonly HashSet<long> _gone = [];
    void NeedRows() { if (!_rowsBusy && Count > 0) { _rowsBusy = true; Run(PumpRows); } }
    async Task PumpRows()
    {
        try
        {
            while (true)
            {
                bool No(long id) => !_cache.ContainsKey(id) && !_gone.Contains(id);
                if (!Around(60).Any(No)) return;
                var see = Around(0).Where(No).ToHashSet(); var want = see.Count > 0 && Rows.Moving ? [.. see] : Around(140).Where(No).ToList();
                var rows = await _db.Run(s => want.Select(s.Row).OfType<ClipRow>().ToList());
                if (_cache.Count > 6000) { var keep = Around(500).Append(_selected).ToHashSet(); foreach (long id in _cache.Keys.Where(k => !keep.Contains(k)).ToList()) _cache.Remove(id); }
                foreach (var r in rows) _cache[r.Id] = r;
                if (rows.Count < want.Count) foreach (long id in want) if (!_cache.ContainsKey(id)) _gone.Add(id); // удалена, пока список старый
                if (see.Count > 0) { Rows.Each(FillItem); SayBubble(); }
                if (rows.Exists(r => r.Id == _selected)) ShowPreview(Chosen);
            }
        }
        finally { _rowsBusy = false; }
    }

    // Миниатюры читает свой поток, чтобы строки их не ждали. Берутся только те, что на экране сейчас, затем соседние
    readonly HashSet<long> _flying = [], _bare = []; int _picsBusy;
    long PicKey(long blob) => Tiles ? blob : -blob; // для строки хватает маленькой картинки
    ImageSource? Thumb(long blob)
    {
        if (_thumbs.TryGetValue(PicKey(blob), out var b)) return b;
        if (_picsBusy < 3 && !_bare.Contains(blob)) { _picsBusy++; DispatcherQueue.TryEnqueue(() => Run(PumpPics)); }
        return null;
    }
    ClipRow? NextPic()
    {
        bool No(long id, out ClipRow? r) => _cache.TryGetValue(id, out r) && r.ImageBlob != 0 && !_thumbs.ContainsKey(PicKey(r.ImageBlob)) && !_flying.Contains(r.ImageBlob) && !_bare.Contains(r.ImageBlob);
        foreach (long id in Around(0)) if (No(id, out var r)) return r;
        if (!Rows.Moving) foreach (long id in Around(Rows.VisibleRows * Rows.Columns)) if (No(id, out var r)) return r;
        return null;
    }
    async Task PumpPics()
    {
        try
        {
            while (NextPic() is { } r)
            {
                long blob = r.ImageBlob, key = PicKey(blob); bool small = !Tiles; _flying.Add(blob);
                try
                {
                    if (await _pics.Run(s => s.Thumb(blob)) is not { } d) { _bare.Add(blob); continue; }
                    var bmp = new BitmapImage(); if (small) { bmp.DecodePixelType = DecodePixelType.Logical; if (r.Width * 22 > r.Height * 32) bmp.DecodePixelHeight = 24; else bmp.DecodePixelWidth = 34; }
                    using (var st = new InMemoryRandomAccessStream()) { await st.WriteAsync(d.AsBuffer()); st.Seek(0); try { await bmp.SetSourceAsync(st); } catch (COMException) { _bare.Add(blob); continue; } }
                    if (_thumbs.TryAdd(key, bmp)) _thumbAge.Enqueue(key);
                    if (_thumbAge.Count > 500) _thumbs.Remove(_thumbAge.Dequeue());
                    if (small == !Tiles) Rows.Each((e, i) => { if (_cache.TryGetValue(IdAt(i), out var x) && x.ImageBlob == blob) { if (e is TileView t) t.Picture(bmp); else ((RowView)e).Picture(bmp); } });
                }
                finally { _flying.Remove(blob); }
            }
        }
        finally { _picsBusy--; }
    }

    void SayBubble()
    {
        if (Bubble.Visibility == Visibility.Visible && Count > 0 && _cache.TryGetValue(IdAt(Math.Min(Count - 1, Rows.FirstRow * Rows.Columns)), out var r)) BubbleText.Text = DateTimeOffset.FromUnixTimeMilliseconds(r.Time).LocalDateTime.ToString("d MMMM yyyy", Say.Ru);
    }

    void Wheel(int delta) => Rows.Nudge(delta / 120.0 * (Tiles ? 1 : 3));

    void SyncBar()
    {
        Bar.Maximum = Rows.MaxFirst; Bar.ViewportSize = Rows.VisibleRows; Bar.LargeChange = Rows.VisibleRows; Bar.SmallChange = 1; Bar.Value = Rows.MaxFirst - Rows.Position;
        Bar.Visibility = Rows.MaxFirst > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- выбор и предпросмотр ----------

    ClipRow? Chosen => _cache.GetValueOrDefault(_selected);

    // выделение нескольких: _marks пуст, пока выбрана одна запись
    readonly HashSet<long> _marks = []; int _anchor;

    void Extend(int i)
    {
        if (Count == 0) return;
        i = Math.Clamp(i, 0, Count - 1); _marks.Clear();
        for (int k = Math.Min(i, _anchor); k <= Math.Max(i, _anchor) && k < Count; k++) _marks.Add(IdAt(k));
        Move(i);
    }
    void Toggle(int i)
    {
        if (_marks.Count == 0) _marks.Add(_selected);
        if (!_marks.Remove(IdAt(i))) _marks.Add(IdAt(i));
        _anchor = i; Move(i);
    }
    void MarkAll() { _marks.Clear(); for (int i = 0; i < Count; i++) _marks.Add(IdAt(i)); Rows.Refresh(); ShowMany(); }
    void ShowMany()
    {
        Many.Visibility = _marks.Count > 1 ? Visibility.Visible : Visibility.Collapsed; Foot.Visibility = _marks.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
        ManyText.Text = $"Выбрано {_marks.Count.ToString("N0", Say.Ru)}"; ManyDelete.Content = _filter.Deleted ? "Вернуть" : "Удалить"; ManyPin.Visibility = _filter.Deleted ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Над чем действуют команды: выделенные по возрастанию (старые первыми) или одна выбранная.</summary>
    long[] Targets { get { if (_marks.Count == 0) return _selected == 0 ? [] : [_selected]; long[] a = [.. _marks]; Array.Sort(a); return a; } }

    void Select(int i) { _marks.Clear(); if (Count == 0) { ShowMany(); return; } _anchor = Math.Clamp(i, 0, Count - 1); Move(i); }

    void Move(int i)
    {
        ShowMany();
        _selIndex = Math.Clamp(i, 0, Count - 1); _selected = IdAt(_selIndex);
        Rows.Reveal(_selIndex);
        ShowPreview(Chosen);
    }

    void ShowPreview(ClipRow? r)
    {
        int gen = ++_previewGen;
        if (r is null) { _about = ""; Foot.Text = Hint(); if (Count == 0) { TextBody.Text = MetaTitle.Text = ""; OpenIt.Visibility = Picture.Visibility = Visibility.Collapsed; } return; }
        string app = _apps.GetValueOrDefault(r.App)?.Name ?? "";
        MetaTitle.Text = r.Title.Length > 0 ? r.Title : r.Url.Length > 0 ? r.Url : app;
        string size = r.Kind switch { ClipKind.Image => $"{r.Width}×{r.Height}", ClipKind.Files => Say.Count(r.Size, "файл", "файла", "файлов"), _ => Say.Count(r.Size, "знак", "знака", "знаков") };
        string extra = (r.Flags & (ClipFlags.Html | ClipFlags.Rtf)) != 0 ? " · с оформлением" : (r.Flags & ClipFlags.Partial) != 0 ? " · сохранено не полностью" : "";
        _about = $"{app}{(app.Length > 0 ? "  ·  " : "")}{Say.When(DateTimeOffset.FromUnixTimeMilliseconds(r.Time).LocalDateTime)} · {size}{(r.Copies > 1 ? $" · скопировано {Say.Count(r.Copies, "раз", "раза", "раз")}" : "")}{extra}"; Foot.Text = Hint();
        if (!_look) return;
        OpenIt.Content = OpenName(r);
        OpenIt.Visibility = r.Kind != ClipKind.Text || r.Size > 20000 ? Visibility.Visible : Visibility.Collapsed;
        bool pic = r.Kind == ClipKind.Image;
        if (!pic) TextBody.Text = r.Preview;
        Run(async () =>
        {
            await Task.Delay(50); // при быстрой прокрутке ничего лишнего не грузим
            if (gen != _previewGen) return;
            if (pic)
            {
                double k = Root.XamlRoot?.RasterizationScale ?? 1; int mw = (int)(Math.Max(300, Look.ActualWidth - 22) * k), mh = (int)(190 * k); long id = r.Id;
                var p = await _db.Run(s => s.ReadImage(id) is { } full ? Premultiply(ImageCodec.Downscale(full, mw, mh)) : null);
                if (gen != _previewGen) return;
                if (p is null) { Picture.Visibility = Visibility.Collapsed; TextPane.Visibility = Visibility.Visible; TextBody.Text = "Картинку не удалось прочитать"; return; }
                var wb = new WriteableBitmap(p.Width, p.Height); p.Bgra.CopyTo(wb.PixelBuffer); wb.Invalidate();
                Picture.Source = wb; Picture.MaxWidth = p.Width / k; Picture.MaxHeight = p.Height / k; Picture.Visibility = Visibility.Visible; TextPane.Visibility = Visibility.Collapsed;
            }
            else
            {
                string t = await _db.Run(s => { string x = s.ReadText(r.Id); return x.Length > 20000 ? x[..20000] + $"\n\n… показано 20 000 из {Say.Count(x.Length, "знака", "знаков", "знаков")}" : x; });
                if (gen != _previewGen) return;
                TextBody.Text = t; TextPane.ChangeView(null, 0, null, true); TextPane.Visibility = Visibility.Visible; Picture.Visibility = Visibility.Collapsed; Picture.Source = null;
            }
        });
    }

    static string OpenName(ClipRow r) => r.Kind switch { ClipKind.Link => "Открыть ссылку", ClipKind.Image => "Открыть картинку", ClipKind.Files => "Показать в папке", _ => "Открыть целиком" };

    void SetLook(bool on) { _look = on; Look.Visibility = on ? Visibility.Visible : Visibility.Collapsed; Picture.Source = null; }
    void ToggleLook()
    {
        SetLook(!_look); Send("preview", _look ? "1" : "0");
        Root.UpdateLayout(); if (Count > 0) Select(_selIndex); Query.Focus(FocusState.Programmatic);
    }

    static MenuFlyoutItem Item(string text, string key, Action a) { var i = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = key }; i.Click += (_, _) => a(); return i; }

    void RowMenu(Windows.Foundation.Point at)
    {
        if (Chosen is not { } r) return;
        var m = new MenuFlyout(); bool many = _marks.Count > 1;
        m.Items.Add(Item(many ? "Вставить вместе" : "Вставить", "Enter", () => Run(() => Paste(false))));
        if (!many) m.Items.Add(Item("Вставить без оформления", "Shift+Enter", () => Run(() => Paste(true))));
        m.Items.Add(Item(many ? "Скопировать вместе" : "Скопировать", "Ctrl+C", () => Run(async () => { if (await Put(false)) Park(); })));
        if (!many) m.Items.Add(Item(OpenName(r), "", () => Run(OpenCurrent)));
        if (!many && CanNear) m.Items.Add(Item("Показать рядом", "Ctrl+J", () => NearClick(r.Id)));
        m.Items.Add(new MenuFlyoutSeparator());
        if (!_filter.Deleted) m.Items.Add(Item(!many && r.Pinned ? "Убрать из избранного" : "В избранное", "Ctrl+P", PinCurrent));
        if (!many && !_filter.Deleted && _filter.App == 0 && _apps.GetValueOrDefault(r.App) is { Name.Length: > 0 } app) m.Items.Add(Item($"Только из «{app.Name}»", "", () => SetFilter(_filter with { App = r.App })));
        m.Items.Add(Item(_filter.Deleted ? "Вернуть в историю" : "Удалить", "Del", DeleteCurrent));
        m.ShowAt(Rows, at);
    }

    void AppsMenu()
    {
        var m = new MenuFlyout();
        if (_filter.App != 0 || _filter.Deleted) { m.Items.Add(Item("Все программы", "", () => SetFilter(_filter with { App = 0, Deleted = false }))); m.Items.Add(new MenuFlyoutSeparator()); }
        foreach (var a in _apps.Values.OrderByDescending(a => a.Count).Where(a => a.Name.Length > 0).Take(16)) { int id = a.Id; m.Items.Add(Item((id == _filter.App ? "✓ " : "") + a.Name, a.Count.ToString("N0", Say.Ru), () => SetFilter(_filter with { App = id, Pinned = false, Deleted = false }))); }
        m.Items.Add(new MenuFlyoutSeparator());
        m.Items.Add(Item("Удалённые за 30 дней", "", () => SetFilter(new(Deleted: true))));
        m.ShowAt(ByApp);
    }

    async Task PickDate()
    {
        if (Count == 0) return;
        long[] ids = [.. _hits ?? _base]; if (_hits is not null) Array.Reverse(ids);
        var now = Chosen is { } r ? DateTimeOffset.FromUnixTimeMilliseconds(r.Time).LocalDateTime.Date : DateTime.Today;
        var picker = new DayPicker(Res, ByDate.Style, now, d => Run(() => GoTo(new DateTimeOffset(d)))); picker.ShowAt(ByDate);
        picker.Days(await _db.Run(s => s.Days(ids)));
    }

    /// <summary>Показывает последнюю запись выбранного дня, а если его нет — ближайшую до него.</summary>
    async Task GoTo(DateTimeOffset day)
    {
        long end = new DateTimeOffset(day.LocalDateTime.Date.AddDays(1)).ToUnixTimeMilliseconds() - 1;
        long[] ids = [.. _hits ?? _base]; bool down = _hits is not null; if (down) Array.Reverse(ids);
        int at = await _db.Run(s => s.IndexAt(ids, end));
        if (Count != ids.Length || Count == 0) return;
        int i = Count - 1 - at; Rows.Update(Count, i / Rows.Columns); Select(i); Query.Focus(FocusState.Programmatic);
    }

    // ---------- «Рядом»: найденная запись среди соседей по времени ----------

    sealed record Back(Filter Filter, string Query, List<long>? Hits, List<long> Base, int Index, int First, bool Whole);
    Back? _back; bool _whole;
    bool CanNear => _back is null && !_filter.Deleted && (_hits is not null || _filter != default);
    void NearClick(long id) => Run(() => ShowNear(id));

    async Task ShowNear(long id)
    {
        if (!CanNear) return;
        var b = new Back(_filter, _query, _hits, _base, (_hits is { } h ? h.IndexOf(id) : _base.Count - 1 - _base.BinarySearch(id)), Rows.FirstRow, _whole); bool tiles = Tiles;
        var ids = await _db.Run(s => new List<long>(s.Ids(default))); int at = ids.BinarySearch(id);
        if (at < 0) { Note("Этой записи в истории уже нет"); return; }
        if (b.Query != _query || b.Filter != _filter) return; // пока читали, человек занялся другим
        _search.Cancel(); _filter = default; _query = ""; _hits = null; _base = ids; _back = b; Query.Text = "";
        if (tiles) UseLayout(); PaintKinds(); SayCount();
        string name = KindList.FirstOrDefault(k => k.Item2 == b.Filter with { App = 0 }).Item1; if (b.Filter.App != 0 && _apps.TryGetValue(b.Filter.App, out var app)) name = app.Name;
        BackText.Text = b.Query.Length > 0 ? $"Назад к поиску «{b.Query}»" : $"Назад: {name}"; BackBar.Visibility = Visibility.Visible; Empty.Visibility = Visibility.Collapsed; Root.UpdateLayout();
        int i = Count - 1 - at; Rows.Update(Count, i - Rows.VisibleRows / 2); Select(i); Query.Focus(FocusState.Programmatic);
    }

    void DropBack() { _back = null; BackBar.Visibility = Visibility.Collapsed; }

    void GoBack()
    {
        if (_back is not { } b) return;
        DropBack(); _filter = b.Filter; _query = b.Query; _hits = b.Hits; _base = b.Base; _whole = b.Whole; Query.Text = b.Query; Query.SelectionStart = b.Query.Length;
        if (Tiles) UseLayout(); PaintKinds(); SayCount(); Root.UpdateLayout();
        Rows.Update(Count, b.First); if (Count > 0) Select(Math.Max(0, b.Index)); Rows.Refresh();
        Run(b.Hits is not null && !b.Whole ? () => Find(b.Query, true) : Soft);
    }

    static Pixels Premultiply(Pixels p)
    {
        if (p.Alpha) for (int i = 0; i < p.Bgra.Length; i += 4) { int a = p.Bgra[i + 3]; for (int c = 0; c < 3; c++) p.Bgra[i + c] = (byte)(p.Bgra[i + c] * a / 255); }
        return p;
    }

    string _about = "";
    string Hint() => _shownNote.Length > 0 ? _shownNote : _undoHint ? (_undo.Length == 1 ? "Запись удалена" : $"Удалено: {_undo.Length.ToString("N0", Say.Ru)}") + ".  Ctrl+Z вернуть" : _status.Length > 0 ? _status : Options.Visibility == Visibility.Visible ? ""
        : _hits is { Count: > 0 } h ? $"Найдено {h.Count.ToString("N0", Say.Ru)}  ·  {_about}" : _about;
    void Note(string s) { _shownNote = s; Foot.Text = Hint(); Run(async () => { await Task.Delay(4000); if (_shownNote == s) { _shownNote = ""; Foot.Text = Hint(); } }); }

    // ---------- клавиши ----------

    bool _catchKey;
    void Keys(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(int vk) => GetAsyncKeyState(vk) < 0;
        bool ctrl = Down(0x11), shift = Down(0x10), alt = Down(0x12);
        if (_catchKey) { e.Handled = true; CatchHotkey((int)e.Key, ctrl, shift, alt, Down(0x5B) || Down(0x5C)); return; }
        if (Command(e.Key, ctrl, shift)) e.Handled = true;
    }

    bool Command(VirtualKey key, bool ctrl, bool shift)
    {
        if (Options.Visibility == Visibility.Visible) { if (key == VirtualKey.Escape) ToggleOptions(); return key == VirtualKey.Escape; }
        int page = Rows.VisibleRows * Rows.Columns, col = Rows.Columns;
        void Go(int i) { if (shift) Extend(i); else Select(i); }
        switch (key)
        {
            case VirtualKey.A when ctrl && Query.SelectionLength == Query.Text.Length: MarkAll(); return true; // первый Ctrl+A выделяет текст поиска, второй — все записи
            case VirtualKey.G when ctrl: Run(PickDate); return true;
            case VirtualKey.J when ctrl: if (_selected != 0) Run(() => ShowNear(_selected)); return true;
            // номера растут вверх и влево: свежее внизу справа
            case VirtualKey.Up: Go(_selIndex + col); return true;
            case VirtualKey.Down: Go(_selIndex - col); return true;
            case VirtualKey.Left when Tiles && Query.Text.Length == 0: Select(_selIndex + 1); return true;
            case VirtualKey.Right when Tiles && Query.Text.Length == 0: Select(_selIndex - 1); return true;
            case VirtualKey.PageUp: Go(_selIndex + page); return true;
            case VirtualKey.PageDown: Go(_selIndex - page); return true;
            case VirtualKey.F3: ToggleLook(); return true;
            case VirtualKey.End when ctrl: Go(0); return true;
            case VirtualKey.Home when ctrl: Go(Count - 1); return true;
            case VirtualKey.Enter: Run(() => Paste(shift)); return true;
            case VirtualKey.Escape: if (_marks.Count > 0) Select(_selIndex); else if (_back is not null) GoBack(); else if (Query.Text.Length > 0) Query.Text = ""; else Park(); return true;
            case VirtualKey.Control: if (!_ctrl) { _ctrl = true; Rows.Refresh(); } return false;
            case VirtualKey.Tab when ctrl: int now = Array.FindIndex(KindList, k => k.Item2 == _filter with { App = 0 }); SetFilter(KindList[(now + (shift ? KindList.Length - 1 : 1)) % KindList.Length].Item2 with { App = _filter.App }); return true;
            case VirtualKey.C when ctrl && (_marks.Count > 0 || Query.SelectionLength == 0) && TextBody.SelectedText.Length == 0: Run(async () => { if (await Put(false)) Park(); }); return true;
            case VirtualKey.P when ctrl: PinCurrent(); return true;
            case VirtualKey.Z when ctrl && _undo.Length > 0: Act(Ipc.Undelete, _undo); _undo = []; _undoHint = false; return true;
            case VirtualKey.Delete when _marks.Count > 0 || Query.SelectionLength == 0 && Query.SelectionStart == Query.Text.Length: DeleteCurrent(); return true;
            case >= VirtualKey.Number1 and <= VirtualKey.Number9 when ctrl:
                int i = Rows.FirstRow * col + (key - VirtualKey.Number1);
                if (i < Count) { Select(i); Run(() => Paste(shift)); }
                return true;
        }
        return false;
    }

    bool Act(uint action, long[] ids) { if (ids.Length == 0) return false; bool ok = Ipc.SendMany(_dir, action, ids); if (!ok) Note("Фоновая программа не отвечает, изменения не сохранены"); return ok; }

    void PinCurrent()
    {
        if (_filter.Deleted) return;
        var ids = Targets; bool all = ids.All(id => _cache.GetValueOrDefault(id)?.Pinned == true);
        if (Act(all ? Ipc.Unpin : Ipc.Pin, ids) && ids.Length > 1) Note((all ? "Убрано из избранного: " : "В избранном: ") + ids.Length.ToString("N0", Say.Ru));
    }

    void DeleteCurrent()
    {
        var ids = Targets; bool back = _filter.Deleted;
        if (!Act(back ? Ipc.Undelete : Ipc.Delete, ids)) return;
        var gone = new HashSet<long>(ids); int at = _marks.Count > 0 ? Math.Min(_selIndex, _anchor) : _selIndex;
        _base.RemoveAll(gone.Contains); _hits?.RemoveAll(gone.Contains); _back?.Base.RemoveAll(gone.Contains); _back?.Hits?.RemoveAll(gone.Contains); _marks.Clear(); _selIndex = at;
        if (back) Note("Возвращено: " + ids.Length.ToString("N0", Say.Ru)); else { _undo = ids; _undoHint = true; }
        ShowList(false); SayCount();
        if (!back) Run(async () => { await Task.Delay(8000); if (_undo == ids) { _undoHint = false; Foot.Text = Hint(); } });
    }

    // ---------- вставка ----------

    async Task<bool> Put(bool plain)
    {
        if (_marks.Count > 1) return await PutMany();
        if (Chosen is not { } r) return false;
        bool ok = await _db.Run(s => { var f = Clipboard.Formats(s, r, plain); return f.Count > 0 && Clipboard.Write(_msg, r.Id, f); });
        if (!ok) Note("Буфер обмена занят другой программой, попробуйте ещё раз");
        return ok;
    }

    /// <summary>Несколько записей вставляются одним текстом, каждая с новой строки, от старых к новым.</summary>
    async Task<bool> PutMany()
    {
        var ids = Targets;
        var (ok, skipped, big) = await _db.Run(s =>
        {
            var sb = new System.Text.StringBuilder(); int skip = 0;
            foreach (long id in ids)
            {
                if (s.Row(id) is not { } r || r.Kind == ClipKind.Image) { skip++; continue; }
                if (sb.Length > 0) sb.Append("\r\n");
                sb.Append(r.Kind == ClipKind.Files ? s.ReadText(id).Replace("\n", "\r\n") : s.ReadText(id));
                if (sb.Length > 50_000_000) return (false, 0, true);
            }
            return (sb.Length > 0 && Clipboard.Write(_msg, 0, Clipboard.TextFormats(sb.ToString())), skip, false);
        });
        if (!ok) Note(big ? "Слишком много текста сразу, выберите меньше записей" : skipped == ids.Length ? "Картинки вставляются по одной" : "Буфер обмена занят другой программой, попробуйте ещё раз");
        return ok;
    }

    async Task Paste(bool plain)
    {
        if (!await Put(plain)) return;
        nint t = _target;
        if (t == 0 || !IsWindow(t) || IsHungAppWindow(t)) { Park(); return; }
        GetWindowThreadProcessId(t, out uint pid);
        if (Integrity(pid) > Integrity((uint)Environment.ProcessId)) { Note("Нажмите Ctrl+V: окно запущено от администратора"); await Task.Delay(1400); Park(); SetForegroundWindow(t); return; }
        SetForegroundWindow(t); // пока наше окно впереди, Windows разрешает передать фокус
        Park();
        for (int i = 0; GetForegroundWindow() != t; i++) { if (i > 50) return; await Task.Delay(10); }
        // Enter, Shift и Win должны быть отпущены, иначе уйдут в чужое окно вместе со вставкой
        for (int i = 0; i < 40 && new[] { 0x0D, 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x01 }.Any(k => GetAsyncKeyState(k) < 0); i++) await Task.Delay(10);
        string cls = ClassName(t);
        if (cls is "TscShellContainerClass") await Task.Delay(150);
        bool ins = cls is "CASCADIA_HOSTING_WINDOW_CLASS" or "mintty" or "PuTTY"; // терминалы: Shift+Insert
        ushort mod = (ushort)(ins ? 0x10 : 0x11), key = (ushort)(ins ? 0x2D : 0x56);
        SendKeys([(mod, false), (key, false), (key, true), (mod, true)]);
    }

    static unsafe void SendKeys((ushort vk, bool up)[] keys)
    {
        var p = stackalloc INPUT[keys.Length];
        for (int i = 0; i < keys.Length; i++)
            p[i] = new() { Type = 1, Key = new() { Vk = keys[i].vk, Scan = (ushort)MapVirtualKeyW(keys[i].vk, 0), Flags = (keys[i].up ? 2u : 0) | (keys[i].vk == 0x2D ? 1u : 0) } };
        SendInput((uint)keys.Length, p, sizeof(INPUT));
    }

    async Task OpenCurrent()
    {
        if (Chosen is not { } r) return;
        string what;
        if (r.Kind == ClipKind.Link) what = (await _db.Run(s => s.ReadText(r.Id))).Trim();
        else if (r.Kind == ClipKind.Files)
        {
            string f = (await _db.Run(s => s.ReadText(r.Id))).Split('\n')[0];
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{f}\"") { UseShellExecute = false }); Park(); return;
        }
        else
        {
            what = Path.Combine(Path.GetTempPath(), $"fastclip-{r.Id}" + (r.Kind == ClipKind.Image ? ".png" : ".txt"));
            await _db.Run(s => { if (r.Kind == ClipKind.Image) File.WriteAllBytes(what, Wic.Encode(s.ReadImage(r.Id) ?? throw new InvalidDataException("Картинка не читается"), false)); else File.WriteAllText(what, s.ReadText(r.Id)); return 0; });
        }
        Park();
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(what) { UseShellExecute = true });
    }

    // ---------- место и размер ----------

    RECT? _place; bool _max; // обычное место в точках экрана и отдельно «развёрнуто»

    /// <summary>Заголовок в цвет темы. Точный цвет понимает только Windows 11, Windows 10 берёт свой тёмный.</summary>
    void Caption()
    {
        bool dark = Root.ActualTheme != ElementTheme.Light;
        DwmSetWindowAttribute(_hwnd, 20 /* IMMERSIVE_DARK_MODE */, dark ? 1 : 0, 4); DwmSetWindowAttribute(_hwnd, 35 /* CAPTION_COLOR */, dark ? 0x211C1A : 0xFDFCFC, 4);
    }

    unsafe void Hook()
    {
        SetWindowSubclass(_hwnd, &FrameProc, 1, 0);
        nint icon = LoadIconW(System.Diagnostics.Process.GetCurrentProcess().MainModule!.BaseAddress, 32512);
        for (nuint i = 0; i < 2; i++) SendMessageTimeoutW(_hwnd, 0x80 /* SETICON */, i, icon, 2, 500, out _);
    }

    [UnmanagedCallersOnly]
    static unsafe nint FrameProc(nint h, uint m, nuint w, nint l, nuint id, nuint data)
    {
        try
        {
            switch (m)
            {
                case 0x24: // GETMINMAXINFO: наименьший размер
                    nint r = DefSubclassProc(h, m, w, l); GetDpiForMonitor(MonitorFromPoint(default, 2), 0, out uint dpi, out _);
                    ((POINT*)l)[3] = new() { X = (int)(MinW * dpi / 96), Y = (int)(MinH * dpi / 96) }; return r;
                case 0x112 when (w & 0xFFF0) == 0xF020: _self.Park(); return 0; // «свернуть» прячет окно в трей
                case 0x232: _self.Moved(); break; // EXITSIZEMOVE
                case 5 when _self._visible && (w == 0 || w == 2) && (w == 2) != _self._max: _self._max = w == 2; _self.Moved(); break;
            }
        }
        catch (Exception e) { Log.Write("рамка: " + e); }
        return DefSubclassProc(h, m, w, l);
    }

    void Moved()
    {
        if (!_visible) return;
        if (!IsZoomed(_hwnd) && !IsIconic(_hwnd)) { GetWindowRect(_hwnd, out var r); _place = r; }
        if (_place is { } p) { string v = $"{p.L},{p.T},{p.R - p.L},{p.B - p.T},{(_max ? 1 : 0)}"; DispatcherQueue.TryEnqueue(() => Send("window", v)); }
    }

    static RECT? Parse(string s) => s.Split(',') is [var x, var y, var w, var h, ..] && int.TryParse(x, out int l) && int.TryParse(y, out int t) && int.TryParse(w, out int cx) && int.TryParse(h, out int cy) && cx > 100 && cy > 100 ? new RECT { L = l, T = t, R = l + cx, B = t + cy } : null;

    /// <summary>Запомненное место. Если того монитора больше нет, окно открывается посередине экрана с указателем.</summary>
    RECT Place()
    {
        nint mon = 0;
        if (_place is { } p) mon = MonitorFromPoint(new() { X = (p.L + p.R) / 2, Y = (p.T + p.B) / 2 }, 0);
        bool known = mon != 0;
        if (!known) { GetCursorPos(out var c); mon = MonitorFromPoint(c, 2); }
        var mi = new MONITORINFO { Size = 40 }; GetMonitorInfoW(mon, ref mi); var a = mi.Work;
        GetDpiForMonitor(mon, 0, out uint dpi, out _);
        int w = known ? _place!.Value.R - _place.Value.L : (int)(W * dpi / 96), h = known ? _place!.Value.B - _place.Value.T : (int)(H * dpi / 96);
        w = Math.Min(w, a.R - a.L); h = Math.Min(h, a.B - a.T);
        int x = Math.Clamp(known ? _place!.Value.L : (a.L + a.R - w) / 2, a.L, a.R - w), y = Math.Clamp(known ? _place!.Value.T : (a.T + a.B - h) / 2, a.T, a.B - h);
        return new() { L = x, T = y, R = x + w, B = y + h };
    }

    // ---------- показ и парковка ----------

    void Cloak(bool on) { int v = on ? 1 : 0; DwmSetWindowAttribute(_hwnd, 13, v, 4); }

    void Park()
    {
        if (Shots) return;
        _visible = false; Cloak(true);
        if (IsZoomed(_hwnd) || IsIconic(_hwnd)) ShowWindow(_hwnd, 4); // обычный размер, без активации; «развёрнуто» помнит _max
        ShowWindow(_hwnd, 0);                                        // фокус возвращается прежнему окну
        SetWindowPos(_hwnd, 0, -32000, -32000, 0, 0, 1 | 4 | 0x10);  // NOSIZE | NOZORDER | NOACTIVATE
        AppWindow.IsShownInSwitchers = false;
        ShowWindow(_hwnd, 8);                                        // SHOWNA: XAML продолжает рисовать
        _undo = []; _undoHint = _ctrl = false; _shownNote = ""; bool near = _back is not null; DropBack();
        if (Options.Visibility == Visibility.Visible) ToggleOptions();
        Picture.Source = null;
        if (Query.Text.Length > 0) Query.Text = "";
        if (_filter != default) SetFilter(default); else if (Count > 0) { if (near) Rows.Update(Count, 0); Select(0); }
    }

    async Task ShowUp(nint from)
    {
        if (_visible) { Park(); return; } // та же клавиша закрывает
        _target = Target(from);
        var at = Place();
        AppWindow.IsShownInSwitchers = true;
        SetWindowPos(_hwnd, -1, at.L, at.T, at.R - at.L, at.B - at.T, 0x10 | 0x20);
        if (_max) ShowWindow(_hwnd, 3);
        _visible = true;
        if (!SetForegroundWindow(_hwnd)) { SendKeys([(0xE8, false), (0xE8, true)]); SetForegroundWindow(_hwnd); }
        Query.Focus(FocusState.Programmatic);
        if (Count > 0) Select(0);
        await Task.WhenAny(Root.XamlRoot is null ? Task.Delay(30) : ElementCompositionCommit(), Task.Delay(120));
        if (_visible) Cloak(false); // при любом исходе окно станет видимым
    }

    Task ElementCompositionCommit() => Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Root).Compositor.RequestCommitAsync().AsTask();

    /// <summary>Куда вставлять. Если окно открыли щелчком по значку, впереди панель задач: берём окно под ней.</summary>
    static nint Target(nint h)
    {
        string c = h == 0 ? "" : ClassName(h);
        return c is "" or "Shell_TrayWnd" or "NotifyIconOverflowWindow" or "Progman" or "WorkerW" || c.StartsWith("FastClip.") ? 0 : h;
    }

    // ---------- сообщения фоновой программы ----------

    static unsafe void MakeMessageWindow()
    {
        fixed (char* n = "FastClip.Ui.Messages") { var c = new WNDCLASSEXW { Size = (uint)sizeof(WNDCLASSEXW), Proc = &Proc, Name = n }; RegisterClassExW(c); }
        _msg = CreateWindowExW(0, "FastClip.Ui.Messages", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
    }

    [UnmanagedCallersOnly]
    static nint Proc(nint h, uint m, nuint w, nint l)
    {
        try
        {
            switch (m)
            {
                case Ipc.Show: _self.Run(() => _self.ShowUp(l)); return 0;
                case Ipc.NewClip: _self.Run(() => _self.Arrived((long)w, l)); return 0;
                case Ipc.Changed: _self.Run(_self.Soft); return 0;
                case Ipc.Status: _self.Run(_self.Status); return 0;
            }
        }
        catch (Exception e) { Log.Write("сообщение: " + e); }
        return DefWindowProcW(h, m, w, l);
    }

    /// <summary>Новая запись: без перечитывания списка, даже если в нём миллион строк.</summary>
    async Task Arrived(long old, long id)
    {
        var (r, apps) = await _db.Run(s => (s.Row(id), s.Apps().ToDictionary(a => a.Id)));
        if (r is null) return;
        _apps = apps; _cache.Remove(old); _cache[id] = r;
        int at = old == 0 ? -1 : _base.BinarySearch(old); if (at >= 0) _base.RemoveAt(at);
        bool fits = _filter.Kind is null || _filter.Kind == r.Kind; fits &= _filter.App == 0 || _filter.App == r.App; fits &= !_filter.Pinned || r.Pinned;
        if (fits && (_base.Count == 0 || _base[^1] < id)) _base.Add(id);
        if (_hits is not null) return;
        bool top = _selIndex == 0 && _marks.Count == 0 || !_visible;
        if (!top && fits && at < 0) { _selIndex++; _anchor++; }
        if (top) ShowList(true); else { Rows.Update(Count, Rows.FirstRow + (fits && at < 0 ? 1 : 0)); }
    }

    async Task Soft()
    {
        int top = Rows.FirstRow, sel = _selIndex; var f = _filter;
        int at = top * Rows.Columns; var seen = _hits is null ? null : Around(0).ToArray();
        var (ids, apps, rows) = await _db.Run(s => { var all = new List<long>(s.Ids(f)); return (all, s.Apps().ToDictionary(a => a.Id), seen is null ? Some(s, all, at) : seen.Select(s.Row).OfType<ClipRow>().ToList()); });
        if (f != _filter) return;
        _base = ids; _apps = apps; _cache.Clear(); foreach (var r in rows) _cache[r.Id] = r; SayCount();
        Rows.Update(Count, top); if (_hits is null) { _selIndex = sel; ShowList(false); }
    }

    // ---------- настройки ----------

    Dictionary<string, string> _set = [];
    async Task Status()
    {
        _set = await _db.Run(s => new[] { "hotkey", "hotkey.ok", "paused", "muted", "window", "preview", "update.auto", "update.state" }.ToDictionary(k => k, k => s.Get(k)));
        _status = _set["paused"] == "1" ? "Запись приостановлена: новые копии не сохраняются" : "";
        Foot.Text = Hint();
        if (Options.Visibility == Visibility.Visible) BuildOptions();
    }

    void ToggleOptions()
    {
        bool on = Options.Visibility != Visibility.Visible; _catchKey = false;
        Options.Visibility = on ? Visibility.Visible : Visibility.Collapsed; Middle.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        GearIcon.Glyph = on ? "\uE72B" : "\uE713"; Kinds.IsHitTestVisible = Query.IsEnabled = Eye.IsEnabled = !on; Kinds.Opacity = Field.Opacity = on ? 0.4 : 1; Query.Opacity = on ? 0 : 1; Foot.Text = Hint();
        if (on) BuildOptions(); else Query.Focus(FocusState.Programmatic);
    }

    void Send(string k, string v) { if (!Ipc.SendSetting(_dir, k, v)) Note("Фоновая программа не отвечает, настройка не сохранена"); }

    void BuildOptions()
    {
        var o = OptionsBody.Children; o.Clear();
        void Line(string name, string about, FrameworkElement control)
        {
            var g = new Grid { ColumnSpacing = 14 }; g.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var t = new StackPanel(); t.Children.Add(new TextBlock { Text = name, FontSize = 14 }); if (about.Length > 0) t.Children.Add(new TextBlock { Text = about, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Res("Ink2") });
            Grid.SetColumn(control, 1); control.HorizontalAlignment = HorizontalAlignment.Right; g.Children.Add(t); g.Children.Add(control); o.Add(g);
        }
        Button B(string text, Action a) { var b = new Button { Content = text, MinWidth = 104, VerticalAlignment = VerticalAlignment.Top }; b.Click += (_, _) => a(); return b; }
        ToggleSwitch Sw(bool v, Action<bool> a) { var t = new ToggleSwitch { IsOn = v, OnContent = "Да", OffContent = "Нет", MinWidth = 0 }; t.Toggled += (_, _) => a(t.IsOn); return t; }

        Line("Горячая клавиша", _set.GetValueOrDefault("hotkey.ok") == "0" ? "Это сочетание занято другой программой, выберите другое" : "Открывает и закрывает историю", B(_catchKey ? "Нажмите сочетание…" : HotkeyName(_set.GetValueOrDefault("hotkey") is { Length: > 0 } h ? h : "6,68"), () => { _catchKey = true; BuildOptions(); }));
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) Line("Запускать вместе с Windows", "", Sw(k?.GetValue("FastClip") is not null, v => Send("autostart", v ? "1" : "0")));
        Line("Приостановить запись", "Новые копии не будут сохраняться", Sw(_set.GetValueOrDefault("paused") == "1", v => Send("paused", v ? "1" : "0")));
        string muted = _set.GetValueOrDefault("muted") ?? "";
        if (Chosen is { } r && _apps.GetValueOrDefault(r.App) is { Path.Length: > 0 } app && !muted.Split('|').Contains(Path.GetFileName(app.Path), StringComparer.OrdinalIgnoreCase))
            Line($"Не сохранять из «{app.Name}»", "Программа выбранной записи. Менеджеры паролей обычно исключают себя сами", B("Не сохранять", () => Send("muted", (muted + "|" + Path.GetFileName(app.Path)).Trim('|'))));
        foreach (var m in muted.Split('|', StringSplitOptions.RemoveEmptyEntries)) Line(m, "Копии из этой программы не сохраняются", B("Снова сохранять", () => Send("muted", string.Join('|', muted.Split('|').Where(x => x != m)))));
        string[] up = (_set.GetValueOrDefault("update.state") ?? "").Split('|', 2); string what = up.Length > 1 ? up[1] : "";
        var (about, press) = up[0] switch
        {
            "checking" => ("Проверяю, есть ли новая…", (Button?)null), "loading" => ($"Загружаю версию {what}…", null), "latest" => ("Это последняя версия", B("Проверить", () => Send("update", "check"))),
            "ready" => ($"Версия {what} загружена" + (_set.GetValueOrDefault("update.auto") != "0" ? ". Поставится сама, когда вы отойдёте от компьютера" : ""), B("Обновить сейчас", () => Send("update", "apply"))),
            "manual" => ($"Есть версия {what}, но папка программы закрыта для записи", B("Скачать", () => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FastClip.Update.Home + "/latest") { UseShellExecute = true }); Park(); })),
            "error" => ("Не получилось обновить: " + what, B("Проверить", () => Send("update", "check"))), _ => ("", B("Проверить", () => Send("update", "check"))),
        };
        Line("Версия " + FastClip.Update.Of(typeof(MainWindow).Assembly), about, press ?? new Button { Content = "Подождите", MinWidth = 104, IsEnabled = false, VerticalAlignment = VerticalAlignment.Top });
        Line("Обновлять автоматически", "Раз в день программа узнаёт на GitHub номер последней версии. Больше она в сеть не выходит", Sw(_set.GetValueOrDefault("update.auto") != "0", v => Send("update.auto", v ? "1" : "0")));
        long size = 0; try { size = new DirectoryInfo(_dir).EnumerateFiles().Sum(f => f.Length); } catch (IOException) { }
        Line("Папка истории", $"{_dir}\nЗанимает {Say.Bytes(size)}", B("Открыть папку", () => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_dir}\"") { UseShellExecute = false }); Park(); }));
        o.Add(new TextBlock { FontSize = 12.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap, Foreground = Res("Ink2"), Text = "Enter — вставить, Shift+Enter — без оформления\nCtrl+1…9 — вставить по номеру, Ctrl+C — только скопировать\nCtrl+P — в избранное, Del — удалить, Ctrl+Z — вернуть\nShift и Ctrl со щелчком, Shift+стрелки, Ctrl+A — выделить несколько\nCtrl+G — перейти к дате, Ctrl+J — что было рядом с найденным\nCtrl+Tab — следующий раздел, F3 — просмотр\nОкно запоминает место и размер" });
    }

    static string HotkeyName(string v)
    {
        var p = v.Split(','); if (p.Length != 2 || !int.TryParse(p[0], out int m) || !int.TryParse(p[1], out int k) || k == 0) return "Не задана";
        string key = k is >= 0x30 and <= 0x5A ? ((char)k).ToString() : k is >= 0x70 and <= 0x87 ? "F" + (k - 0x6F) : ((VirtualKey)k).ToString();
        return ((m & 2) != 0 ? "Ctrl+" : "") + ((m & 1) != 0 ? "Alt+" : "") + ((m & 8) != 0 ? "Win+" : "") + ((m & 4) != 0 ? "Shift+" : "") + key;
    }

    void CatchHotkey(int vk, bool ctrl, bool shift, bool alt, bool win)
    {
        if (vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5) return;
        if (vk == 0x1B) { _catchKey = false; BuildOptions(); return; }
        int m = (alt ? 1 : 0) | (ctrl ? 2 : 0) | (shift ? 4 : 0) | (win ? 8 : 0);
        if ((m & ~4) == 0 && vk is < 0x70 or > 0x87) { Note("Добавьте Ctrl, Alt или Win"); return; }
        _catchKey = false; Send("hotkey", $"{m},{vk}");
    }

    // ---------- снимки для проверки: окно остаётся невидимым ----------

    static bool Bench => Program.Args.Contains("--bench");
    static bool Shots => Program.Args.Contains("--shots") || Bench;

    /// <summary>Замер прокрутки на настоящей истории: только чтение, окно невидимо, в файл попадают одни числа.</summary>
    async Task BenchScroll()
    {
        string to = Program.Args[Array.IndexOf(Program.Args, "--bench") + 1]; var text = new System.Text.StringBuilder();
        (int rows, int thumbs) Missing()
        {
            int a = 0, b = 0;
            for (int i = Rows.FirstRow * Rows.Columns; i < Math.Min(Count, (Rows.FirstRow + Rows.VisibleRows) * Rows.Columns); i++) if (!_cache.TryGetValue(IdAt(i), out var r)) a++; else if (r.ImageBlob != 0 && !_thumbs.ContainsKey(PicKey(r.ImageBlob)) && !_bare.Contains(r.ImageBlob)) b++;
            return (a, b);
        }
        async Task<double> Ready(int limit = 20000) { var w = System.Diagnostics.Stopwatch.StartNew(); while (Missing() != (0, 0) && w.ElapsedMilliseconds < limit) await Task.Delay(5); return w.Elapsed.TotalMilliseconds; }
        async Task Drive(string name, int frames, int start, Action<int> step)
        {
            Rows.Update(Count, start); await Ready(); await Task.Delay(400);
            var gap = new List<double>(); var cost = new List<double>(); int n = 0, blank = 0, bare = 0; double last = 0; var w = System.Diagnostics.Stopwatch.StartNew(); var end = new TaskCompletionSource();
            void Tick(object? s, object e)
            {
                double now = w.Elapsed.TotalMilliseconds; if (n > 0) gap.Add(now - last); last = now;
                var (a, b) = Missing(); if (a > 0) blank++; if (b > 0) bare++;
                if (n++ == frames) { CompositionTarget.Rendering -= Tick; end.SetResult(); return; }
                double t = w.Elapsed.TotalMilliseconds; step(n); cost.Add(w.Elapsed.TotalMilliseconds - t);
            }
            CompositionTarget.Rendering += Tick; await end.Task; double ready = await Ready(); gap.Sort(); cost.Sort();
            double P(List<double> l, double q) => l[(int)Math.Min(l.Count - 1, l.Count * q)];
            text.AppendLine($"{name}: кадр p50 {P(gap, .5):F1} p95 {P(gap, .95):F1} max {gap[^1]:F1} мс; работа на шаг p50 {P(cost, .5):F2} p95 {P(cost, .95):F2} мс; кадров с пустыми строками {blank}, без миниатюр {bare} из {frames}; после остановки готово через {ready:F0} мс");
        }
        try
        {
            AppWindow.IsShownInSwitchers = true; SetWindowPos(_hwnd, 0, -32000, -32000, W, H, 4 | 0x10 | 0x20); await Task.Delay(2500);
            text.AppendLine($"записей {Count}, строк на экране {Rows.VisibleRows}");
            int far = Count / 3;
            await Drive("покой", 120, far, n => { });
            await Drive("колесо", 240, far, n => { if (n % 3 == 0) Wheel(120); });
            await Drive("колесо быстро", 240, far + 3000, n => Wheel(120));
            await Drive("полоса", 120, 0, n => Rows.DragTo((double)Rows.MaxFirst * n / 120));
            SetFilter(new(ClipKind.Image)); await Task.Delay(1500); text.AppendLine($"фото {Count}, колонок {Rows.Columns}");
            await Drive("фото, колесо", 240, Rows.MaxFirst / 3, n => { if (n % 3 == 0) Wheel(120); });
            await Drive("фото, полоса", 120, 0, n => Rows.DragTo((double)Rows.MaxFirst * n / 120));
            text.AppendLine($"память {System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 >> 20} МБ");
        }
        catch (Exception e) { text.AppendLine(e.ToString()); }
        File.WriteAllText(to, text.ToString()); Environment.Exit(0);
    }
    async Task TakeShots()
    {
        string dir = Program.Args[Array.IndexOf(Program.Args, "--shots") + 1]; Directory.CreateDirectory(dir);
        async Task Snap(string name, UIElement? what = null)
        {
            await Task.Delay(700);
            var rt = new RenderTargetBitmap(); await rt.RenderAsync(what ?? Root);
            var px = (await rt.GetPixelsAsync()).ToArray();
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), Wic.Encode(new(rt.PixelWidth, rt.PixelHeight, px, false), false));
        }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            AppWindow.IsShownInSwitchers = true; SetWindowPos(_hwnd, 0, -32000, -32000, W, H, 4 | 0x10 | 0x20); await Task.Delay(2500);
            await Snap("1-all");
            for (int i = 0; i < 5; i++) Command(VirtualKey.Up, false, false); SetLook(true); Root.UpdateLayout(); Select(1); await Snap("2-look"); SetLook(false); Root.UpdateLayout();
            Extend(6); await Snap("2-many"); Select(0); await GoTo(DateTimeOffset.Now.AddDays(-20)); await Snap("2-date"); SetFilter(new(ClipKind.Image)); await Snap("3-photos");
            SetFilter(default); await Task.Delay(300); Query.Text = Program.Args.Contains("--q") ? Program.Args[Array.IndexOf(Program.Args, "--q") + 1] : "clip"; await Snap("4-search");
            Select(3); await Snap("4-search-near");
            // нажатия попадают туда, где строка видна: элементы сдвинуты без раскладки, и на полпути прокрутки тоже
            string hit = ""; void Hit(string when) { int bad = 0; double h = Rows.RowHeight; Rows.Each((e, i) => { double y = e.TransformToVisual(Rows).TransformPoint(new(0, 0)).Y + h / 2; if (y > 1 && y < Rows.ActualHeight - 1 && Rows.IndexAt(new(50, y)) != i) bad++; if (y > h && i == 3 && when == "стоя") { var p = Rows.TransformToVisual(null).TransformPoint(new(Rows.ActualWidth - 75, y)); if (!VisualTreeHelper.FindElementsInHostCoordinates(p, Root).Any(x => x is Button)) bad += 100; } }); hit += $"{when}: промахов {bad}; "; }
            Hit("стоя"); Rows.Nudge(40); await Task.Delay(60); Hit("на ходу " + Rows.Position.ToString("F2")); await Task.Delay(900); Hit("после " + Rows.Position); Rows.Update(Count, 0); Select(3); File.WriteAllText(Path.Combine(dir, "hit.txt"), hit); await ShowNear(IdAt(3)); await Snap("4-near"); GoBack(); await Snap("4-back");
            Query.Text = "жъщжъщ"; await Snap("5-nothing"); Query.Text = ""; await Task.Delay(300);
            var cal = new DayPicker(Res, ByDate.Style, DateTime.Today, _ => { }); cal.ShowAt(ByDate); cal.Days(await _db.Run(s => s.Days([.. _base]))); cal.Panel.Background = Res("Surface"); await Snap("9-calendar", cal.Panel); cal.Hide();
            Rows.Update(Count, Count / 2); await Snap("6-middle");
            ToggleOptions(); await Snap("7-options"); ToggleOptions();
            Root.RequestedTheme = Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark; PaintKinds(); await Snap("8-other-theme");
            var t = new List<double>(); var rnd = new Random(1);
            for (int i = 0; i < 300; i++) { sw.Restart(); Rows.Update(Count, rnd.Next(Math.Max(1, Count))); t.Add(sw.Elapsed.TotalMilliseconds); await Task.Delay(1); }
            t.Sort(); File.WriteAllText(Path.Combine(dir, "numbers.txt"), $"rows {Count}; jump on UI thread p50 {t[150]:F2} ms p95 {t[285]:F2} ms; private {System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 >> 20} MB; working set {Environment.WorkingSet >> 20} MB");
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(dir, "error.txt"), e.ToString()); }
        Environment.Exit(0);
    }
}

/// <summary>Одна и та же клавиша в русской и английской раскладке.</summary>
static class Layout
{
    const string En = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>", Ru = "ёйцукенгшщзхъфывапролджэячсмитьбюЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ";
    public static string? Swap(string s)
    {
        bool ru = s.Any(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё'); string a = ru ? Ru : En, b = ru ? En : Ru;
        return string.Concat(s.Select(c => a.IndexOf(c) is >= 0 and var i ? b[i] : c));
    }
}
