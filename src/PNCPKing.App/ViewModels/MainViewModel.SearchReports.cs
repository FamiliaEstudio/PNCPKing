using PNCPKing.Core.Quotations;

namespace PNCPKing.App.ViewModels;

public sealed partial class MainViewModel
{
    private QuotationSearchJournal? _searchJournal;
    internal QuotationSearchJournal SearchJournal => _searchJournal ??= new();
    public string TrackingLabel => SelectedQuotationProject is { } p && _searchJournal?.Tracking(p.Id) == true
        ? "Desligar acompanhamento das pesquisas" : "Ligar acompanhamento das pesquisas";
    internal void TrackingChanged() => OnPropertyChanged(nameof(TrackingLabel));
}
