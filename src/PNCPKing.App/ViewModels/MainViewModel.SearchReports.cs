using PNCPKing.Core.Quotations;
using PNCPKing.Core.Models;
using PNCPKing.Core.Search;

namespace PNCPKing.App.ViewModels;

public sealed partial class MainViewModel
{
    private QuotationSearchJournal? _searchJournal;
    internal QuotationSearchJournal SearchJournal => _searchJournal ??= new();
    public bool CanTrackQuotation => SelectedQuotationProject != null;
    public bool IsTrackingQuotation => SelectedQuotationProject is { } project && _searchJournal?.Tracking(project.Id) == true;
    private bool _trackMainSearch;
    private QuotationLineDisplay? _searchReportTarget;
    private QuotationSearchJournal.MainRun? _mainSearchReport;
    private string _mainReportStatus = "";

    public IEnumerable<QuotationLineDisplay>? MainReportItems => _trackMainSearch ? QuotationLines : null;
    public QuotationLineDisplay? SearchReportTarget
    {
        get => _searchReportTarget;
        set => SetProperty(ref _searchReportTarget, value);
    }
    public string MainReportStatus
    {
        get => _mainReportStatus;
        private set => SetProperty(ref _mainReportStatus, value);
    }
    public string SearchTrackingScope => SelectedQuotationProject is { } project
        ? project.Name : "Escolha uma cotação";
    public string SearchTrackingHelp => SelectedQuotationProject is { } project
        ? $"Em {project.Name}, registra as buscas de Abrir item e as buscas principais iniciadas com um item escolhido."
        : "Escolha uma cotação na aba Cotações para acompanhar suas buscas.";

    private void BeginMainSearchReport(SearchQuery query, IReadOnlyList<SearchExpression> criteria)
    {
        if (SelectedQuotationProject is not { } project || SearchReportTarget?.Line is not { } line ||
            line.ProjectId != project.Id)
        {
            MainReportStatus = "Busca sem item. Não registrada.";
            return;
        }
        try
        {
            // Both summaries already belong to the running app; their absence never triggers a coverage read.
            var items = _lastPriceCacheProgress;
            var prices = _lastNationalPriceIndexProgress;
            var complete = items is { Status: Core.Models.PriceCacheStatus.Complete, PendingContracts: 0, FailedContracts: 0 } &&
                prices is { Status: Core.Models.PriceCacheStatus.Complete, PendingContracts: 0, FailedContracts: 0 } &&
                items.CompletedContracts == items.TotalContracts && prices.CompletedItems == prices.EligibleItems &&
                items.StartDate <= query.StartDate && items.EndDate >= query.EndDate &&
                prices.StartDate <= query.StartDate && prices.EndDate >= query.EndDate;
            _mainSearchReport = _searchJournal?.BeginMain(project.Id, line.Id, line.EffectiveDisplayName, query, criteria, complete);
            MainReportStatus = _mainSearchReport == null ? "Não foi possível registrar esta busca." :
                $"Busca vinculada a {QuotationSearchJournal.Short(line.EffectiveDisplayName, 80)}.";
        }
        catch (Exception) { MainReportStatus = "Não foi possível registrar esta busca."; }
    }

    private void CloseMainSearchReport(string reason)
    {
        if (_mainSearchReport is not { } report) return;
        _mainSearchReport = null;
        report.Close(reason);
    }

    internal void TrackingChanged()
    {
        _trackMainSearch = IsTrackingQuotation;
        if (!_trackMainSearch)
        {
            CloseMainSearchReport("Período encerrado.");
            SearchReportTarget = null;
        }
        MainReportStatus = _trackMainSearch ? "Sem item, a busca segue sem registro." : "";
        OnPropertyChanged(nameof(MainReportItems));
        OnPropertyChanged(nameof(IsTrackingQuotation));
        OnPropertyChanged(nameof(CanTrackQuotation));
        OnPropertyChanged(nameof(SearchTrackingScope));
        OnPropertyChanged(nameof(SearchTrackingHelp));
    }
}
