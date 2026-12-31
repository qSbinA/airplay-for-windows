// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows.Threading;
using WinPlay.App.Localization;
using WinPlay.App.Services;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.ViewModels;

/// <summary>Level chips of the log viewer.</summary>
public enum LogLevelFilter { All, InfoPlus, WarningsPlus, Errors }

/// <summary>ObservableCollection that can swap its whole content with one Reset notification.</summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>One line of the log viewer.</summary>
public sealed class LogRow : ObservableObject
{
    private bool _expanded;
    private string? _time;

    public LogRow(LogEntry entry, long sequence)
    {
        Entry = entry;
        Sequence = sequence;
    }

    public LogEntry Entry { get; }

    /// <summary>Arrival order; used to keep copies in order and to trim the oldest rows.</summary>
    public long Sequence { get; }

    public LogLevel Level => Entry.Level;
    public string Time => _time ??= Entry.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
    public string Category => Entry.Category;
    public string CategoryText => "[" + Entry.Category + "]";
    public string Message => Entry.Message;
    public string? Exception => Entry.Exception;
    public bool HasException => !string.IsNullOrEmpty(Entry.Exception);

    /// <summary>Expanded rows wrap the full message and show the exception text.</summary>
    public bool IsExpanded
    {
        get => _expanded;
        set => SetProperty(ref _expanded, value);
    }

    public bool Matches(string search) =>
        Entry.Message.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Entry.Category.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (Entry.Exception?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>A category chip; none selected means every category.</summary>
public sealed class CategoryFilter : ObservableObject
{
    private readonly Action _changed;
    private bool _selected;

    public CategoryFilter(string name, Action changed)
    {
        Name = name;
        _changed = changed;
    }

    public string Name { get; }

    public bool IsSelected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) _changed(); }
    }

    internal void SetSilently(bool value)
    {
        _selected = value;
        OnPropertyChanged(nameof(IsSelected));
    }
}

/// <summary>Live mirroring numbers for one destination (the stats card at the top of the Logs page).</summary>
public sealed class MirrorStatsCard : ObservableObject
{
    private MirrorStatsSample _s;

    public MirrorStatsCard(MirrorStatsSample sample) => _s = sample;

    public string Key => _s.Key;

    public void Update(MirrorStatsSample sample)
    {
        _s = sample;
        OnPropertyChanged(string.Empty); // every value moves each second
    }

    public string DeviceName => _s.DeviceName;
    public string Resolution => _s.Capture.Width > 0 ? $"{_s.Capture.Width}×{_s.Capture.Height}" : "—";
    public string Fps => _s.Capture.TargetFps > 0 ? $"{_s.Fps:0} / {_s.Capture.TargetFps}" : $"{_s.Fps:0}";
    public string Mbps => (_s.Mbps >= 10 ? $"{_s.Mbps:0}" : $"{_s.Mbps:0.0}")
        + (_s.Capture.BitrateMbps > 0 ? $" / {_s.Capture.BitrateMbps}" : "");
    public string Frames => $"{_s.Send.FramesSent.ToString("N0", CultureInfo.CurrentCulture)} / {_s.Send.FramesDropped.ToString("N0", CultureInfo.CurrentCulture)}";
    public string Keyframes => _s.Send.KeyframesSent.ToString("N0", CultureInfo.CurrentCulture);
    public string Congestion => _s.Send.CongestionEvents.ToString(CultureInfo.CurrentCulture);
    public string Encoder => string.IsNullOrEmpty(_s.Capture.EncoderName) ? "—" : _s.Capture.EncoderName;
    public string Hdr => _s.Capture.Hdr ? Loc.T("On (tone-mapped)") : Loc.T("Off");
    public string Recoveries => _s.Capture.CaptureRecoveries.ToString(CultureInfo.CurrentCulture);
    public string Restarts => _s.Capture.EncoderRestarts.ToString(CultureInfo.CurrentCulture);
    public string Uptime
    {
        get
        {
            var t = _s.Uptime;
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString("m\\:ss", CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>
/// The in-panel log viewer. While <see cref="Activate"/>d it listens to <see cref="Log.EntryWritten"/>
/// (any thread) through a lock-free queue and moves new entries into the bound list in batches
/// every 250 ms on the UI thread. Deactivated, it holds no subscription and runs no timer.
/// </summary>
public sealed class LogsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DrainInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);
    private const int Capacity = Log.RingCapacity;
    /// <summary>Above this many changes in one batch, one Reset is cheaper than single adds/removes.</summary>
    private const int ResetThreshold = 150;

    private readonly ConcurrentQueue<LogEntry> _queue = new();
    private readonly List<LogRow> _all = new(Capacity);
    private readonly List<LogEntry> _pending = [];
    private readonly Dictionary<string, CategoryFilter> _categoryByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _drainTimer;
    private readonly DispatcherTimer _searchTimer;
    private int _queued;
    private long _sequence;
    private bool _active;
    private bool _paused;
    private HashSet<LogEntry>? _dedupe;
    private LogLevelFilter _levelFilter = LogLevelFilter.All;
    private string _searchText = "";
    private string _appliedSearch = "";
    private bool _showCategories;

    public LogsViewModel(MainViewModel main, Dispatcher dispatcher)
    {
        Main = main;
        _drainTimer = new DispatcherTimer(DrainInterval, DispatcherPriority.Background, (_, _) => Drain(), dispatcher);
        _drainTimer.Stop();
        _searchTimer = new DispatcherTimer(SearchDelay, DispatcherPriority.Input, (_, _) =>
        {
            _searchTimer!.Stop();
            ApplySearch();
        }, dispatcher);
        _searchTimer.Stop();
    }

    public MainViewModel Main { get; }

    /// <summary>Rows that pass the filters, oldest first.</summary>
    public BulkObservableCollection<LogRow> Visible { get; } = [];

    /// <summary>Categories seen so far, alphabetical.</summary>
    public ObservableCollection<CategoryFilter> Categories { get; } = [];

    /// <summary>Mirroring stats, one card per mirroring destination.</summary>
    public ObservableCollection<MirrorStatsCard> StatsCards { get; } = [];

    public bool HasStats => StatsCards.Count > 0;

    // ------------------------------------------------------------ filters

    public LogLevelFilter LevelFilter
    {
        get => _levelFilter;
        set
        {
            if (!SetProperty(ref _levelFilter, value)) return;
            OnPropertyChanged(nameof(FilterAll));
            OnPropertyChanged(nameof(FilterInfo));
            OnPropertyChanged(nameof(FilterWarnings));
            OnPropertyChanged(nameof(FilterErrors));
            Rebuild();
        }
    }

    public bool FilterAll { get => _levelFilter == LogLevelFilter.All; set { if (value) LevelFilter = LogLevelFilter.All; } }
    public bool FilterInfo { get => _levelFilter == LogLevelFilter.InfoPlus; set { if (value) LevelFilter = LogLevelFilter.InfoPlus; } }
    public bool FilterWarnings { get => _levelFilter == LogLevelFilter.WarningsPlus; set { if (value) LevelFilter = LogLevelFilter.WarningsPlus; } }
    public bool FilterErrors { get => _levelFilter == LogLevelFilter.Errors; set { if (value) LevelFilter = LogLevelFilter.Errors; } }

    /// <summary>Search text; the list follows 250 ms after the last keystroke.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? "")) return;
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    /// <summary>Category chips are folded away until asked for (they take room in a 360 px panel).</summary>
    public bool ShowCategories
    {
        get => _showCategories;
        set => SetProperty(ref _showCategories, value);
    }

    public bool HasCategoryFilter => Categories.Any(c => c.IsSelected);

    /// <summary>"Filter" or "Filter (2)" (short: it shares a row with the level chips).</summary>
    public string CategoryButtonText
    {
        get
        {
            int n = Categories.Count(c => c.IsSelected);
            return n == 0 ? Loc.T("Filter") : Loc.F("Filter ({0})", n);
        }
    }

    public void ClearCategoryFilter()
    {
        foreach (var c in Categories) c.SetSilently(false);
        OnCategoriesChanged();
    }

    // ------------------------------------------------------------ status

    public bool IsPaused
    {
        get => _paused;
        set
        {
            if (!SetProperty(ref _paused, value)) return;
            if (!value && _pending.Count > 0)
            {
                var pending = _pending.ToList();
                _pending.Clear();
                Append(pending);
            }
            OnPropertyChanged(nameof(PauseGlyph));
            OnPropertyChanged(nameof(PauseTip));
            OnPropertyChanged(nameof(CountText));
        }
    }

    public string PauseGlyph => _paused ? PlayGlyph : PauseGlyphChar; // Play / Pause
    private static readonly string PlayGlyph = ((char)0xE768).ToString();
    private static readonly string PauseGlyphChar = ((char)0xE769).ToString();

    public string PauseTip => _paused ? Loc.T("Resume live view") : Loc.T("Pause live view");

    /// <summary>"120 of 840" / "Paused · 12 new".</summary>
    public string CountText => _paused
        ? Loc.F("Paused · {0} new", _pending.Count)
        : Visible.Count == _all.Count ? Loc.F("{0} entries", _all.Count) : Loc.F("{0} of {1}", Visible.Count, _all.Count);

    /// <summary>What is being recorded right now (the level is set in Settings).</summary>
    public string RecordingText => Log.MinimumLevel switch
    {
        LogLevel.Trace => Loc.T("Recording everything (Trace)"),
        LogLevel.Debug => Loc.T("Recording Debug and above"),
        LogLevel.Info => Loc.T("Recording Info and above · more detail in Settings"),
        LogLevel.Warning => Loc.T("Recording warnings and errors only"),
        LogLevel.Error => Loc.T("Recording errors only"),
        _ => Loc.T("Logging is off"),
    };

    // ------------------------------------------------------------ lifecycle

    /// <summary>Loads the buffer and starts following new entries (page became visible).</summary>
    public void Activate()
    {
        if (_active) return;
        _active = true;
        OnPropertyChanged(string.Empty); // the language may have changed since the last visit

        // Subscribe before the snapshot so nothing is missed; overlap is removed in the first drain.
        Log.EntryWritten += OnEntryWritten;
        var snapshot = Log.Snapshot();
        _dedupe = snapshot.Count == 0 ? null : new HashSet<LogEntry>(snapshot.Skip(Math.Max(0, snapshot.Count - 256)));

        _all.Clear();
        _pending.Clear();
        foreach (var entry in snapshot)
        {
            _all.Add(new LogRow(entry, _sequence++));
            NoteCategory(entry.Category);
        }
        Rebuild();
        OnPropertyChanged(nameof(RecordingText));

        Main.StatsUpdated += OnStatsUpdated;
        OnStatsUpdated();
        _drainTimer.Start();
    }

    /// <summary>Stops listening and drops queued entries (page hidden).</summary>
    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        Log.EntryWritten -= OnEntryWritten;
        Main.StatsUpdated -= OnStatsUpdated;
        _drainTimer.Stop();
        _searchTimer.Stop();
        while (_queue.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _queued, 0);
        _dedupe = null;
    }

    public void Dispose()
    {
        Deactivate();
        _all.Clear();
        _pending.Clear();
        Visible.ReplaceAll([]);
        StatsCards.Clear();
    }

    // Called on whatever thread logged: must stay tiny.
    private void OnEntryWritten(LogEntry entry)
    {
        _queue.Enqueue(entry);
        // Bounded: a log storm while the UI is busy must not grow memory.
        if (Interlocked.Increment(ref _queued) > Capacity * 2 && _queue.TryDequeue(out _))
            Interlocked.Decrement(ref _queued);
    }

    private void Drain()
    {
        if (_queue.IsEmpty) return;
        var batch = new List<LogEntry>(Math.Min(Volatile.Read(ref _queued), Capacity * 2) + 8);
        while (_queue.TryDequeue(out var entry))
        {
            Interlocked.Decrement(ref _queued);
            if (_dedupe is not null && _dedupe.Contains(entry)) continue;
            batch.Add(entry);
        }
        _dedupe = null;
        if (batch.Count == 0) return;

        if (_paused)
        {
            _pending.AddRange(batch);
            if (_pending.Count > Capacity) _pending.RemoveRange(0, _pending.Count - Capacity);
            OnPropertyChanged(nameof(CountText));
            return;
        }
        Append(batch);
    }

    private void Append(List<LogEntry> entries)
    {
        if (entries.Count > Capacity) entries = entries.GetRange(entries.Count - Capacity, Capacity);
        var added = new List<LogRow>(entries.Count);
        foreach (var entry in entries)
        {
            var row = new LogRow(entry, _sequence++);
            _all.Add(row);
            added.Add(row);
            NoteCategory(entry.Category);
        }

        long trimmedThrough = -1;
        int overflow = _all.Count - Capacity;
        if (overflow > 0)
        {
            trimmedThrough = _all[overflow - 1].Sequence;
            _all.RemoveRange(0, overflow);
        }

        var matching = added.Where(PassesFilters).ToList();
        int removeCount = 0;
        if (trimmedThrough >= 0)
            while (removeCount < Visible.Count && Visible[removeCount].Sequence <= trimmedThrough) removeCount++;

        if (matching.Count + removeCount > ResetThreshold)
        {
            Visible.ReplaceAll(_all.Where(PassesFilters));
        }
        else
        {
            for (int i = 0; i < removeCount; i++) Visible.RemoveAt(0);
            foreach (var row in matching) Visible.Add(row);
        }
        OnPropertyChanged(nameof(CountText));
    }

    // ------------------------------------------------------------ filtering

    private bool PassesFilters(LogRow row)
    {
        var min = _levelFilter switch
        {
            LogLevelFilter.InfoPlus => LogLevel.Info,
            LogLevelFilter.WarningsPlus => LogLevel.Warning,
            LogLevelFilter.Errors => LogLevel.Error,
            _ => LogLevel.Trace,
        };
        if (row.Level < min) return false;
        if (HasCategoryFilter && !(_categoryByName.TryGetValue(row.Category, out var c) && c.IsSelected)) return false;
        return _appliedSearch.Length == 0 || row.Matches(_appliedSearch);
    }

    private void ApplySearch()
    {
        string next = _searchText.Trim();
        if (next == _appliedSearch) return;
        _appliedSearch = next;
        Rebuild();
    }

    private void Rebuild()
    {
        Visible.ReplaceAll(_all.Where(PassesFilters));
        OnPropertyChanged(nameof(CountText));
    }

    private void NoteCategory(string name)
    {
        if (string.IsNullOrEmpty(name) || _categoryByName.ContainsKey(name)) return;
        var chip = new CategoryFilter(name, OnCategoriesChanged);
        _categoryByName[name] = chip;
        int index = 0;
        while (index < Categories.Count && string.Compare(Categories[index].Name, name, StringComparison.OrdinalIgnoreCase) < 0) index++;
        Categories.Insert(index, chip);
    }

    private void OnCategoriesChanged()
    {
        OnPropertyChanged(nameof(HasCategoryFilter));
        OnPropertyChanged(nameof(CategoryButtonText));
        Rebuild();
    }

    // ------------------------------------------------------------ actions

    /// <summary>Empties the in-memory buffer (log files are untouched).</summary>
    public void Clear()
    {
        Log.ClearBuffer();
        while (_queue.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _queued, 0);
        _dedupe = null;
        _all.Clear();
        _pending.Clear();
        Visible.ReplaceAll([]);
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>The given rows as log-file lines, oldest first.</summary>
    public static string FormatRows(IEnumerable<LogRow> rows)
    {
        var sb = new StringBuilder();
        foreach (var row in rows.OrderBy(r => r.Sequence)) sb.AppendLine(row.Entry.Format());
        return sb.ToString();
    }

    // ------------------------------------------------------------ stats

    private void OnStatsUpdated()
    {
        var samples = Main.CurrentStats;
        bool had = StatsCards.Count > 0;
        for (int i = StatsCards.Count - 1; i >= 0; i--)
            if (!samples.Any(s => s.Key == StatsCards[i].Key)) StatsCards.RemoveAt(i);
        foreach (var sample in samples)
        {
            var card = StatsCards.FirstOrDefault(c => c.Key == sample.Key);
            if (card is null) StatsCards.Add(new MirrorStatsCard(sample));
            else card.Update(sample);
        }
        if (had != StatsCards.Count > 0) OnPropertyChanged(nameof(HasStats));
    }
}
