using PNCPKing.Core.Models;

namespace PNCPKing.Core.Quotations;

// Optional tap on the effective workspace and the rows already produced by one local item search.
public sealed class QuotationItemObservation
{
    private readonly QuotationSearchJournal.RecordedCriterion _entry;
    private readonly QuotationItemSearchCheckpoint? _previous;
    private readonly DocumentedFilter _requested;
    private bool _bound, _missingCacheSeen;
    private QuotationItemObservation(QuotationSearchJournal.RecordedCriterion entry, QuotationItemSearchCheckpoint? previous, DocumentedFilter requested)
        => (_entry, _previous, _requested) = (entry, previous, requested);

    public static Task? PrepareResume(QuotationSearchJournal journal, Guid project, QuotationItemSearchWorkspace workspace) =>
        journal.PrepareResume(project, workspace.LineId, Area(workspace.Slot), workspace.Checkpoint);

    public static QuotationItemObservation? Begin(QuotationSearchJournal journal, Guid project, string projectName,
        string item, QuotationItemSearchWorkspace requested, bool restart, ItemSearchPromptSet? saved = null, string? imported = null)
    {
        try
        {
            var filter = Definition(requested);
            var group = restart ? null : journal.Resume(project, requested.LineId, filter, requested.Checkpoint);
            var resume = group != null;
            if (!resume) group = journal.Begin(project, projectName, requested.LineId, item);
            var entry = resume ? group!.Entry : group!.Add(filter);
            if (entry == null) return null;
            if (!resume && (saved != null || !string.IsNullOrWhiteSpace(imported)))
            {
                var prompts = new List<SavedSearchPrompt>(3);
                void Add(string area, string? text)
                {
                    if (!string.IsNullOrWhiteSpace(text)) prompts.Add(new(area, QuotationSearchJournal.Short(text, 512)));
                }
                Add("Item · restritivo", saved?.RestrictiveText ?? imported);
                Add("Item · intermediário", saved?.IntermediateText);
                Add("Item · amplo", saved?.BroadText);
                group!.Saved = prompts.ToArray();
            }
            var tap = new QuotationItemObservation(entry, resume ? requested.Checkpoint : null, filter);
            entry.Start();
            return tap;
        }
        catch (Exception) { return null; } // A reporting failure must never prevent the user's search.
    }

    private static string Area(ItemSearchPromptSlot slot) => slot switch
    {
        ItemSearchPromptSlot.Restrictive => "Item · restritivo", ItemSearchPromptSlot.Intermediate => "Item · intermediário",
        ItemSearchPromptSlot.Broad => "Item · amplo", _ => "Item · personalizado"
    };

    public static DocumentedFilter Definition(QuotationItemSearchWorkspace w) => new(Area(w.Slot), w.SearchText,
        w.GeoFilter, w.StartDate, w.EndDate, w.Sort, w.MinimumUnitPrice, w.MaximumUnitPrice, w.BatchCount);

    private bool Matches(QuotationItemSearchWorkspace w) => _requested.Area == Area(w.Slot) &&
        _requested.Text == w.SearchText && _requested.Geography == w.GeoFilter &&
        _requested.From == w.StartDate && _requested.To == w.EndDate && _requested.Sort == w.Sort &&
        _requested.Minimum == w.MinimumUnitPrice && _requested.Maximum == w.MaximumUnitPrice && _requested.BatchSize == w.BatchCount;

    public void Bind(QuotationItemSearchWorkspace actual)
    {
        try
        {
            _bound = Matches(actual);
            if (!_bound) _entry.Partial("Parâmetros aplicados divergiram do pedido. Retorno sem atribuição.");
            else if (_previous != actual.Checkpoint &&
                     (actual.Checkpoint.ContractsExamined > 0 || actual.Checkpoint.CandidateSetExhausted || actual.Checkpoint.Cursor != null))
                _entry.Partial("Retomada de uma posição anterior. Só os novos retornos foram observados.");
        }
        catch (Exception) { Fail(); }
    }

    public void Deliver(IReadOnlyList<ItemSearchRow> rows, bool incompleteCache)
    {
        if (!_bound || (rows.Count == 0 && (!incompleteCache || _missingCacheSeen))) return;
        try
        {
            _entry.Rows(rows, incompleteCache && !_missingCacheSeen);
            _missingCacheSeen |= incompleteCache;
        }
        catch (Exception) { Fail(); }
    }
    public Task? PendingArchive => _entry.PendingArchive;
    public void UncertainPage() => _entry.Partial("Página vazia com continuação indicada.");
    public void Finish(QuotationItemSearchWorkspace actual)
    {
        if (!_bound) return;
        if (!Matches(actual)) _entry.Partial("O recorte se alterou durante a conclusão.");
        _entry.End(actual.Checkpoint.CandidateSetExhausted, actual.Checkpoint);
    }
    public void Fail() => _entry.Partial("A execução foi interrompida ou não pôde ser confirmada.");
}
