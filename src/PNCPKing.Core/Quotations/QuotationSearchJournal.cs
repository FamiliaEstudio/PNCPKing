using PNCPKing.Core.Models;
using PNCPKing.Core.Search;

namespace PNCPKing.Core.Quotations;

public sealed record DocumentedFilter(string Area, string Text, SearchGeoFilter Geography, DateOnly From,
    DateOnly To, SearchSort Sort, decimal? Minimum, decimal? Maximum, int BatchSize, bool MainPrices = false);
public readonly record struct DocumentedResult(string Description, long? ScaledValue, DateOnly? Date, string Status)
{
    public decimal? Value => DecimalScale.FromScaled(ScaledValue);
}
public sealed record SavedSearchPrompt(string Area, string Text);
public sealed record SearchEntry(Guid ItemId, string Item, DocumentedFilter Filter, DateTimeOffset Time,
    bool Started, int Actions, bool Exhausted, string Limitation, int Count, DocumentedResult[] Results, SavedSearchPrompt[] Saved)
{
    internal SearchReportArchive.Series? Overflow { get; init; }
    internal int OverflowCount { get; init; }
    public int DetailCount => Results.Length + OverflowCount;
    public IEnumerable<DocumentedResult> ReturnedResults() => Overflow == null ? Results : Results.Concat(Overflow.Read(OverflowCount));
    public bool Partial => !Started || !Exhausted || Limitation.Length > 0 || DetailCount < Count || Overflow?.Failed == true;
    public bool LocalZero => Count == 0 && !Partial;
}
public readonly record struct SearchReportFileIo(long Reads, long ReadBytes, long Writes, long WrittenBytes);
public sealed record SearchReport(Guid ProjectId, string Project, DateTimeOffset Start, DateTimeOffset End,
    int Unrecorded, SearchEntry[] Entries, IReadOnlyDictionary<Guid, string> Notes)
{
    internal SearchReportArchive? Archive { get; init; }
    public SearchReportFileIo TemporaryFileIo => Archive?.Measure() ?? default;
    internal int ArchivedCount { get; init; }
    internal int FirstArchived { get; init; }
    public int CriterionCount => ArchivedCount + Entries.Length;
    public IEnumerable<SearchEntry> AllEntries()
    {
        for (var i = 0; i < ArchivedCount; i++) yield return Archive!.ReadHeader(FirstArchived + i).Entry;
        foreach (var entry in Entries) yield return entry;
    }
}

// Capture retains only compact report fields. Spilled blocks belong to this process and never touch the search database.
public sealed class QuotationSearchJournal
{
    public const int MaxPeriods = 4, MaxCriteria = 1024, MaxResults = 4096, MaxPerCriterion = 128;
    private const int RecentItems = 24;
    private readonly object _gate = new();
    private readonly List<Period> _periods = [];
    private readonly LinkedList<SearchGroup> _recent = [];
    private Period? _active;

    public sealed class Period(Guid projectId, string name)
    {
        public Guid ProjectId { get; } = projectId;
        public string Name { get; } = Short(name, 160);
        public DateTimeOffset Start { get; } = DateTimeOffset.Now;
        public DateTimeOffset? End { get; internal set; }
        internal List<RecordedCriterion> Entries { get; } = [];
        internal Dictionary<Guid, SearchGroup> LastByItem { get; } = [];
        internal Dictionary<(Guid, string), SearchGroup> BySlot { get; } = [];
        internal Dictionary<Guid, string> Notes { get; } = [];
        internal int RowCount, ArchivedCount, MainRuns, Unrecorded;
        internal SearchReportArchive? Archive;
        internal SearchReportArchive Storage => Archive ??= new();

        internal void Register(RecordedCriterion entry)
        {
            if (Entries.Count == MaxCriteria)
            {
                const int batch = MaxCriteria / 2;
                var headers = new SearchReportArchive.Header[batch];
                for (var i = 0; i < batch; i++)
                {
                    var older = Entries[i];
                    older.Archived = true;
                    headers[i] = older.Header();
                    var group = older.Group;
                    if (LastByItem.GetValueOrDefault(group.ItemId) == group) LastByItem.Remove(group.ItemId);
                    var key = (group.ItemId, older.Filter.Area);
                    if (BySlot.GetValueOrDefault(key) == group) BySlot.Remove(key);
                }
                if (!Storage.Save(headers))
                {
                    Unrecorded++;
                    throw new IOException("Arquivo temporário de critérios indisponível.");
                }
                Entries.RemoveRange(0, batch);
                ArchivedCount += batch;
            }
            entry.Number = ArchivedCount + Entries.Count;
            entry.InPeriod = true;
            if (entry.Group.FirstCriterion < 0) entry.Group.FirstCriterion = entry.Number;
            Entries.Add(entry);
        }
        public override string ToString() => $"{Name} · {Start:dd/MM HH:mm:ss} – {End:HH:mm:ss}";
    }

    public bool Tracking(Guid project) { lock (_gate) return _active?.ProjectId == project; }
    public Period[] Periods(Guid? project)
    {
        lock (_gate) return _periods.Where(p => (project == null || p.ProjectId == project) && p.End.HasValue).ToArray();
    }
    public bool Start(Guid project, string name)
    {
        lock (_gate)
        {
            if (_active != null || _periods.Count >= MaxPeriods) return false;
            _active = new Period(project, name);
            _periods.Add(_active);
            return true;
        }
    }

    public Period? Stop(Guid project) => Stop(project, "Período encerrado antes do fim do recorte.");

    private Period? Stop(Guid project, string reason)
    {
        lock (_gate)
        {
            if (_active?.ProjectId != project) return null;
            var period = _active;
            foreach (var entry in period.Entries) if (entry.Filter.MainPrices) entry.Interrupt(reason);
            period.End = DateTimeOffset.Now;
            _active = null;
            return period;
        }
    }

    public void Leave(Guid project)
    {
        lock (_gate)
        {
            Stop(project, "A cotação mudou durante a pesquisa.");
            foreach (var group in _recent.Where(g => g.ProjectId == project)) group.Sealed = true;
        }
    }

    public void Forget(Period period)
    {
        lock (_gate)
        {
            if (!period.End.HasValue || !_periods.Remove(period)) return;
            for (var node = _recent.First; node != null;)
            {
                var next = node.Next;
                if (node.Value.Period == period && node.Value.Planned > 0) _recent.Remove(node);
                node = next;
            }
            period.Entries.Clear(); period.LastByItem.Clear(); period.BySlot.Clear(); period.Notes.Clear();
        }
    }
    public SearchGroup? Latest(Guid project, Guid item)
    {
        lock (_gate) return _recent.LastOrDefault(g => g.ProjectId == project && g.ItemId == item) ??
            _periods.LastOrDefault(p => p.ProjectId == project && p.LastByItem.ContainsKey(item))?.LastByItem[item];
    }

    public async Task<SearchGroup?> LatestAsync(Guid project, Guid item)
    {
        var recent = Latest(project, item);
        if (recent != null) return recent;
        (Period Period, int Count)[] periods;
        lock (_gate) periods = _periods.Where(p => p.ProjectId == project && p.ArchivedCount > 0)
            .Reverse().Select(p => (p, p.ArchivedCount)).ToArray();
        foreach (var (period, count) in periods)
        {
            var entry = await FindArchived(period, count, item, null).ConfigureAwait(false);
            if (entry == null) continue;
            lock (_gate) if (_periods.Contains(period)) return SearchGroup.FromArchive(this, period, entry);
        }
        return null;
    }

    private static Task<SearchReportArchive.Header?> FindArchived(Period period, int count, Guid item, string? area) =>
        Task.Run(() =>
        {
            for (var i = count - 1; i >= 0; i--)
            {
                var record = period.Storage.ReadHeader(i);
                if (record.Entry.ItemId == item && (area == null || record.Entry.Filter.Area == area)) return record;
            }
            return null;
        });

    internal Task? PrepareResume(Guid project, Guid item, string area, QuotationItemSearchCheckpoint checkpoint)
    {
        lock (_gate)
        {
            if (_active is not { ArchivedCount: > 0 } p || p.ProjectId != project ||
                p.BySlot.ContainsKey((item, area)) || checkpoint.ContractsExamined == 0 && checkpoint.Cursor == null ||
                _recent.Any(g => g.ProjectId == project && g.ItemId == item && g.Entry?.Filter.Area == area)) return null;
            return Restore(p, p.ArchivedCount);
        }

        async Task Restore(Period period, int count)
        {
            try
            {
                var h = await FindArchived(period, count, item, area).ConfigureAwait(false);
                if (h == null || h.Sealed || h.Position != checkpoint) return;
                lock (_gate)
                    if (ReferenceEquals(_active, period) && !period.BySlot.ContainsKey((item, area)))
                        Remember(SearchGroup.FromArchive(this, period, h));
            }
            catch (IOException) { /* The search still resumes from its own checkpoint. */ }
        }
    }

    internal SearchGroup? Resume(Guid project, Guid item, DocumentedFilter filter, QuotationItemSearchCheckpoint position)
    {
        lock (_gate)
        {
            var period = _active?.ProjectId == project ? _active : null;
            var group = period?.BySlot.GetValueOrDefault((item, filter.Area)) ?? Latest(project, item);
            if (group == null || !group.Resumes(filter, position)) return null;
            if (period != null && group.Entry?.Archived != true) period.LastByItem[item] = group;
            Remember(group);
            return group;
        }
    }

    private void Remember(SearchGroup group)
    {
        var previous = _recent.LastOrDefault(g => g.ProjectId == group.ProjectId && g.ItemId == group.ItemId);
        if (previous != null)
        {
            if (!ReferenceEquals(previous, group) && previous.Period == null) previous.Sealed = true;
            _recent.Remove(previous);
        }
        if (_recent.Count >= RecentItems)
        {
            if (_recent.First!.Value.Period == null) _recent.First.Value.Sealed = true;
            _recent.RemoveFirst();
        }
        _recent.AddLast(group);
    }

    public SearchGroup Begin(Guid project, string name, Guid item, string label)
    {
        lock (_gate)
        {
            var previous = _recent.LastOrDefault(g => g.ProjectId == project && g.ItemId == item);
            var group = new SearchGroup(this, project, Short(name, 160), item, Short(label, 180),
                _active?.ProjectId == project ? _active : null);
            group.Note = _active?.ProjectId == project && _active.Notes.TryGetValue(item, out var note) ? note : previous?.Note ?? "";
            Remember(group);
            return group;
        }
    }

    public SearchGroup CreateStandalone(Guid project, string name, Guid item, string label, DateTimeOffset start) =>
        new(this, project, Short(name, 160), item, Short(label, 180), null) { Start = start };

    public void KeepStandalone(SearchGroup group)
    {
        if (group.Owner != this || group.Period != null) throw new ArgumentException("Relatório avulso inválido.", nameof(group));
        lock (_gate) { group.Sealed = true; Remember(group); }
    }

    public MainRun? BeginMain(Guid project, Guid item, string label, SearchQuery query,
        IReadOnlyList<SearchExpression> criteria, bool cacheComplete)
    {
        lock (_gate)
        {
            if (_active is not { } period || period.ProjectId != project ||
                query.StartDate is not { } from || query.EndDate is not { } to) return null;
            var count = criteria.Count;
            if (count == 0) return null;
            var group = new SearchGroup(this, project, period.Name, item, Short(label, 180), period) { Planned = count };
            var entries = new RecordedCriterion[count];
            var number = ++period.MainRuns;
            for (var i = 0; i < count; i++)
            {
                var area = $"Tela principal · busca {number} · trecho {i + 1}/{criteria.Count}";
                var filter = new DocumentedFilter(area, Short(criteria[i].OriginalText, 512), query.EffectiveGeoFilter,
                    from, to, query.Sort, null, null, ItemSearchDefaults.ContractsPerBatch, MainPrices: true);
                entries[i] = new RecordedCriterion(group, filter);
                period.Register(entries[i]);
            }
            group.Note = period.Notes.GetValueOrDefault(item, "");
            period.LastByItem[item] = group;
            Remember(group);
            return new MainRun(group, entries, query, criteria, cacheComplete);
        }
    }

    public sealed class MainRun
    {
        private readonly SearchGroup _group;
        private readonly RecordedCriterion[] _entries;
        private readonly SearchQuery _query;
        private readonly IReadOnlyList<SearchExpression> _criteria;
        private readonly bool _cacheComplete;
        private (decimal? Min, decimal? Max)? _range;

        internal MainRun(SearchGroup group, RecordedCriterion[] entries, SearchQuery query,
            IReadOnlyList<SearchExpression> criteria, bool cacheComplete)
            => (_group, _entries, _query, _criteria, _cacheComplete) = (group, entries, query, criteria, cacheComplete);

        public RecordedCriterion? BeginPage(int part, SearchQuery query, decimal? minimum, decimal? maximum, int pageSize)
        {
            lock (_group.Owner._gate)
            {
                if (!_group.Open || (uint)part >= _entries.Length) return null;
                if (query.Text != _criteria[part].OriginalText || query.StartDate != _query.StartDate ||
                    query.EndDate != _query.EndDate || query.EffectiveGeoFilter != _query.EffectiveGeoFilter ||
                    query.Sort != _query.Sort || (_range.HasValue && _range.Value != (minimum, maximum)))
                {
                    Close("O recorte mudou antes da continuação.");
                    return null;
                }
                _range ??= (minimum, maximum);
                var entry = _entries[part];
                entry.Start();
                entry.SetMainPage(minimum, maximum, pageSize);
                if (!_cacheComplete) entry.Partial("A cobertura do cache local não estava confirmada para o período.");
                return entry;
            }
        }

        public void Close(string reason)
        {
            lock (_group.Owner._gate)
            {
                if (!_group.Open) return;
                foreach (var entry in _entries) entry.Interrupt(reason);
                _group.Sealed = true;
            }
        }
    }

    public sealed class SearchGroup
    {
        internal SearchGroup(QuotationSearchJournal owner, Guid project, string name, Guid item, string label, Period? period)
            => (Owner, ProjectId, Project, ItemId, Item, Period) = (owner, project, name, item, label, period);
        internal QuotationSearchJournal Owner { get; }
        internal Period? Period { get; }
        public Guid ProjectId { get; }
        public Guid ItemId { get; }
        public string Item { get; }
        public string Project { get; }
        internal bool Sealed;
        internal string Note = "";
        public string NoteText { get { lock (Owner._gate) return Note; } }
        internal SavedSearchPrompt[] Saved = [];
        internal int FirstCriterion = -1, Planned;
        internal DateTimeOffset Start { get; set; } = DateTimeOffset.Now;
        internal SearchReportArchive? SingleArchive;
        internal DateTimeOffset? LastActionEnd;
        internal RecordedCriterion? Entry { get; private set; }
        internal bool Open => !Sealed && Period?.End == null;

        public RecordedCriterion? Add(DocumentedFilter filter)
        {
            lock (Owner._gate)
            {
                if (!Open) return null;
                var criterion = new RecordedCriterion(this, filter with { Text = Short(filter.Text, 512) });
                Entry = criterion;
                if (Period is { } p)
                {
                    p.Register(criterion);
                    if (p.BySlot.TryGetValue((ItemId, filter.Area), out var earlier)) earlier.Sealed = true;
                    p.BySlot[(ItemId, filter.Area)] = this;
                    p.LastByItem[ItemId] = this;
                }
                return criterion;
            }
        }
        internal static SearchGroup FromArchive(QuotationSearchJournal owner, Period period, SearchReportArchive.Header h)
        {
            var e = h.Entry;
            var group = new SearchGroup(owner, period.ProjectId, period.Name, e.ItemId, e.Item, period)
            {
                FirstCriterion = h.GroupFirst, Planned = h.GroupSize, Start = h.GroupStart, LastActionEnd = h.GroupEnd,
                Saved = e.Saved, Sealed = h.Sealed, Note = period.Notes.GetValueOrDefault(e.ItemId, h.Note)
            };
            if (group.Planned == 0) group.Entry = RecordedCriterion.FromArchive(group, h);
            return group;
        }
        public bool Resumes(DocumentedFilter filter, QuotationItemSearchCheckpoint position)
        {
            lock (Owner._gate) return Open && ReferenceEquals(Period, Owner._active) && Entry?.Filter == filter && Entry.Position == position;
        }
        public void SetNote(string value)
        {
            lock (Owner._gate)
            {
                Note = Short(value, 240);
                if (Period is { End: null } p && (Entry?.InPeriod == true || Planned > 0)) p.Notes[ItemId] = Note;
            }
        }
        public SearchReport Snapshot()
        {
            lock (Owner._gate)
            {
                var notes = new Dictionary<Guid, string> { [ItemId] = Note };
                var end = LastActionEnd ?? Period?.End ?? DateTimeOffset.Now;
                if (Planned > 0 && Period is { } p)
                {
                    var archived = Math.Clamp(p.ArchivedCount - FirstCriterion, 0, Planned);
                    var hot = p.Entries.Skip(Math.Max(0, FirstCriterion - p.ArchivedCount)).Take(Planned - archived);
                    return new(ProjectId, Project, Start, end, 0, hot.Select(e => e.Snapshot()).ToArray(), notes)
                        { Archive = p.Archive, FirstArchived = FirstCriterion, ArchivedCount = archived };
                }
                return new(ProjectId, Project, Start, end, 0, Entry is { } entry ? [entry.Snapshot()] : [], notes);
            }
        }
    }

    public sealed class RecordedCriterion
    {
        private readonly SearchGroup _group;
        internal RecordedCriterion(SearchGroup group, DocumentedFilter filter) => (_group, Filter) = (group, filter);
        internal bool InPeriod, Archived;
        internal int Number;
        internal SearchGroup Group => _group;
        private SearchReportArchive.Series? _overflow;
        private int _overflowCount;
        public Task? PendingArchive => _overflow?.Backpressure;
        internal QuotationItemSearchCheckpoint? Position;
        public DocumentedFilter Filter { get; private set; }
        private DateTimeOffset _time = DateTimeOffset.Now;
        private readonly List<DocumentedResult> _results = [];
        private int _count, _actions;
        private bool _started, _exhausted;
        private string _limitation = "";
        public void Start(DateTimeOffset? startedAt = null)
        {
            lock (_group.Owner._gate) { if (_group.Open) { if (!_started) _time = startedAt ?? DateTimeOffset.Now; _started = true; _actions++; _exhausted = false; Position = null; _group.LastActionEnd = null; SaveIfArchived(); } }
        }
        internal void SetMainPage(decimal? minimum, decimal? maximum, int size)
        {
            Filter = Filter with { Minimum = minimum, Maximum = maximum, BatchSize = Math.Max(_actions == 1 ? 0 : Filter.BatchSize, size) };
            SaveIfArchived();
        }
        internal void Interrupt(string why)
        {
            if (!_started || _exhausted || !_group.Open) return;
            if (_limitation.Length == 0) { _limitation = why; SaveIfArchived(); }
        }
        public void Partial(string why)
        {
            lock (_group.Owner._gate) if (_group.Open && _limitation.Length == 0) { _limitation = why; SaveIfArchived(); }
        }
        public void Rows(IReadOnlyList<ItemSearchRow> rows, bool incompleteCache = false, int skip = 0)
        {
            lock (_group.Owner._gate)
            {
                if (!_group.Open) return;
                if (incompleteCache && _limitation.Length == 0) _limitation = "Há cache local ausente ou desatualizado.";
                _count += rows.Count - skip;
                var i = skip;
                while (i < rows.Count && _overflow == null && _results.Count < MaxPerCriterion &&
                       (!InPeriod || _group.Period!.RowCount < MaxResults))
                {
                    _results.Add(Describe(rows[i++]));
                    if (InPeriod) _group.Period!.RowCount++;
                }
                if (i < rows.Count)
                {
                    var store = _group.Period?.Storage ?? (_group.SingleArchive ??= new());
                    _overflow ??= new(store);
                    while (i < rows.Count)
                    {
                        var block = new DocumentedResult[Math.Min(rows.Count - i, SearchReportArchive.BlockSize)];
                        for (var j = 0; j < block.Length; j++) block[j] = Describe(rows[i++]);
                        if (!_overflow.Append(block)) { _limitation = "Falha ao guardar os detalhes no arquivo temporário."; break; }
                        _overflowCount += block.Length;
                    }
                }
                SaveIfArchived();
            }
        }
        private static DocumentedResult Describe(ItemSearchRow row) => new(Short(row.Item.Description, 94),
            row.Result?.HomologatedUnitValueScaled, row.Result?.ResultDate,
            row.Result is { IsActive: false } ? "cancelado na origem" : "");

        internal SearchReportArchive.Header Header() => new(Number, Snapshot(), Position,
            _group.Start, _group.LastActionEnd, _group.Note, _group.Sealed, _group.FirstCriterion, _group.Planned);

        internal static RecordedCriterion FromArchive(SearchGroup group, SearchReportArchive.Header h)
        {
            var e = h.Entry;
            var result = new RecordedCriterion(group, e.Filter)
            {
                InPeriod = true, Archived = true, Number = h.Id, Position = h.Position,
                _time = e.Time, _count = e.Count, _actions = e.Actions, _started = e.Started,
                _exhausted = e.Exhausted, _limitation = e.Limitation, _overflow = e.Overflow, _overflowCount = e.OverflowCount
            };
            result._results.AddRange(e.Results);
            return result;
        }

        private void SaveIfArchived()
        {
            if (Archived && !_group.Period!.Storage.Save([Header()])) _limitation = "Falha no arquivo temporário de critérios.";
        }

        public void End(bool exhausted, QuotationItemSearchCheckpoint? position = null, DateTimeOffset? endedAt = null)
        {
            lock (_group.Owner._gate) if (_group.Open) { _exhausted = exhausted; Position = position; _group.LastActionEnd = endedAt ?? DateTimeOffset.Now; SaveIfArchived(); }
        }
        internal SearchEntry Snapshot() => new(_group.ItemId, _group.Item, Filter, _time, _started, _actions, _exhausted,
            _limitation, _count, _results.ToArray(), _group.Saved) { Overflow = _overflow, OverflowCount = _overflowCount };
    }

    public SearchReport Snapshot(Period period)
    {
        lock (_gate) return new(period.ProjectId, period.Name, period.Start, period.End ?? DateTimeOffset.Now,
            period.Unrecorded, period.Entries.Select(e => e.Snapshot()).ToArray(), new Dictionary<Guid, string>(period.Notes))
            { Archive = period.Archive, ArchivedCount = period.ArchivedCount };
    }

    public static string Short(string? text, int length)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var shortened = text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 2]) ? length - 2 : length - 1)] + "…";
        return shortened.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }
}
