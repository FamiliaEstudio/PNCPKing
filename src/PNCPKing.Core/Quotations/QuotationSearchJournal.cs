using PNCPKing.Core.Models;

namespace PNCPKing.Core.Quotations;

public sealed record DocumentedFilter(string Area, string Text, SearchGeoFilter Geography, DateOnly From,
    DateOnly To, SearchSort Sort, decimal? Minimum, decimal? Maximum, int BatchSize);
public sealed record DocumentedResult(string Description, decimal? Value, DateOnly? Date, string Status);
public sealed record SavedSearchPrompt(string Area, string Text);
public sealed record SearchEntry(Guid ItemId, string Item, DocumentedFilter Filter, DateTimeOffset Time,
    bool Started, int Actions, bool Exhausted, string Limitation, int Count, DocumentedResult[] Results, SavedSearchPrompt[] Saved)
{
    public bool Partial => !Started || !Exhausted || Limitation.Length > 0 || Results.Length < Count;
    public bool LocalZero => Count == 0 && !Partial;
}
public sealed record SearchReport(Guid ProjectId, string Project, DateTimeOffset Start, DateTimeOffset End,
    int Unrecorded, SearchEntry[] Entries, IReadOnlyDictionary<Guid, string> Notes);

// All retained fields are scalars or bounded text. No repository, document, grid row or I/O is retained.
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
        internal int RowCount, Unrecorded;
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

    public Period? Stop(Guid project)
    {
        lock (_gate)
        {
            if (_active?.ProjectId != project) return null;
            var period = _active;
            period.End = DateTimeOffset.Now;
            _active = null;
            return period;
        }
    }

    public void Leave(Guid project)
    {
        lock (_gate)
        {
            Stop(project);
            foreach (var group in _recent.Where(g => g.ProjectId == project)) group.Sealed = true;
        }
    }

    public void Forget(Period period)
    {
        lock (_gate)
        {
            if (!period.End.HasValue || !_periods.Remove(period)) return;
            period.Entries.Clear(); period.LastByItem.Clear(); period.BySlot.Clear(); period.Notes.Clear();
        }
    }
    public SearchGroup? Latest(Guid project, Guid item)
    {
        lock (_gate) return _recent.LastOrDefault(g => g.ProjectId == project && g.ItemId == item) ??
            _periods.LastOrDefault(p => p.ProjectId == project && p.LastByItem.ContainsKey(item))?.LastByItem[item];
    }

    internal SearchGroup? Resume(Guid project, Guid item, DocumentedFilter filter, QuotationItemSearchCheckpoint position)
    {
        lock (_gate)
        {
            var period = _active?.ProjectId == project ? _active : null;
            var group = period?.BySlot.GetValueOrDefault((item, filter.Area)) ?? Latest(project, item);
            if (group == null || !group.Resumes(filter, position)) return null;
            if (period != null) period.LastByItem[item] = group;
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
        internal DateTimeOffset Start { get; } = DateTimeOffset.Now;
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
                    if (p.Entries.Count < MaxCriteria)
                    {
                        if (p.BySlot.TryGetValue((ItemId, filter.Area), out var earlier)) earlier.Sealed = true;
                        p.BySlot[(ItemId, filter.Area)] = this;
                        p.Entries.Add(criterion); p.LastByItem[ItemId] = this; criterion.InPeriod = true;
                    }
                    else p.Unrecorded++;
                }
                return criterion;
            }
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
                if (Period is { End: null } p && Entry?.InPeriod == true) p.Notes[ItemId] = Note;
            }
        }
        public SearchReport Snapshot()
        {
            lock (Owner._gate) return new(ProjectId, Project, Start, LastActionEnd ?? Period?.End ?? DateTimeOffset.Now, 0,
                Entry is { } entry ? [entry.Snapshot()] : [], new Dictionary<Guid, string> { [ItemId] = Note });
        }
    }

    public sealed class RecordedCriterion
    {
        private readonly SearchGroup _group;
        internal RecordedCriterion(SearchGroup group, DocumentedFilter filter) => (_group, Filter) = (group, filter);
        internal bool InPeriod;
        internal QuotationItemSearchCheckpoint? Position;
        public DocumentedFilter Filter { get; }
        private readonly DateTimeOffset _time = DateTimeOffset.Now;
        private readonly List<DocumentedResult> _results = [];
        private int _count, _actions;
        private bool _started, _exhausted;
        private string _limitation = "";
        public void Start()
        {
            lock (_group.Owner._gate) { if (_group.Open) { _started = true; _actions++; _exhausted = false; Position = null; _group.LastActionEnd = null; } }
        }
        public void Partial(string why)
        {
            lock (_group.Owner._gate) if (_group.Open && _limitation.Length == 0) _limitation = why;
        }
        public void Rows(IReadOnlyList<ItemSearchRow> rows, bool incompleteCache = false)
        {
            lock (_group.Owner._gate)
            {
                if (!_group.Open) return;
                if (incompleteCache) Partial("Há cache local ausente ou desatualizado.");
                _count += rows.Count;
                for (var i = 0; i < rows.Count && _results.Count < MaxPerCriterion; i++)
                {
                    if (InPeriod && _group.Period!.RowCount >= MaxResults) break;
                    var row = rows[i];
                    _results.Add(new(Short(row.Item.Description, 94), row.HomologatedUnitValue,
                        row.Result?.ResultDate, row.Result is { IsActive: false } ? "cancelado na origem" : ""));
                    if (InPeriod) _group.Period!.RowCount++;
                }
            }
        }
        public void End(bool exhausted, QuotationItemSearchCheckpoint? position = null)
        {
            lock (_group.Owner._gate) if (_group.Open) { _exhausted = exhausted; Position = position; _group.LastActionEnd = DateTimeOffset.Now; }
        }
        internal SearchEntry Snapshot() => new(_group.ItemId, _group.Item, Filter, _time, _started, _actions, _exhausted,
            _limitation, _count, _results.ToArray(), _group.Saved);
    }

    public SearchReport Snapshot(Period period)
    {
        lock (_gate) return new(period.ProjectId, period.Name, period.Start, period.End ?? DateTimeOffset.Now,
            period.Unrecorded, period.Entries.Select(e => e.Snapshot()).ToArray(), new Dictionary<Guid, string>(period.Notes));
    }

    public static string Short(string? text, int length)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var shortened = text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 2]) ? length - 2 : length - 1)] + "…";
        return shortened.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }
}
