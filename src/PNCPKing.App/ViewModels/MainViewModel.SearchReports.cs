using PNCPKing.Core.Quotations;

namespace PNCPKing.App.ViewModels;

public sealed partial class MainViewModel
{
    private QuotationSearchJournal? _searchJournal;
    internal QuotationSearchJournal SearchJournal => _searchJournal ??= new();
    public bool CanTrackQuotation => SelectedQuotationProject != null;
    public bool IsTrackingQuotation => SelectedQuotationProject is { } project && _searchJournal?.Tracking(project.Id) == true;
    public string SearchTrackingScope => SelectedQuotationProject is { } project
        ? $"Em Abrir item · {project.Name}" : "Escolha uma cotação";
    public string SearchTrackingHelp => SelectedQuotationProject is { } project
        ? $"Registra somente as buscas feitas em Abrir item, na cotação {project.Name}. A busca geral desta tela fica fora do período."
        : "Escolha uma cotação na aba Cotações para acompanhar as buscas feitas em Abrir item.";

    internal void TrackingChanged()
    {
        OnPropertyChanged(nameof(IsTrackingQuotation));
        OnPropertyChanged(nameof(CanTrackQuotation));
        OnPropertyChanged(nameof(SearchTrackingScope));
        OnPropertyChanged(nameof(SearchTrackingHelp));
    }
}
