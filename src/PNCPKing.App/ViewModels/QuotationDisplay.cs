using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;

namespace PNCPKing.App.ViewModels;

public sealed record QuotationProjectDisplay(QuotationProject Source)
{
    public Guid Id => Source.Id;
    public string Name => Source.Name;
    public override string ToString() => Name;
}

public sealed record ManualBasketLineChoice(QuotationLine? Line, bool HasBasket = false)
{
    public string Label => Line?.EffectiveDisplayName ?? "Novo item";

    public static (ManualBasketLineChoice[] Choices, int OpeningIndex) ForProject(
        QuotationProject project, IReadOnlyList<QuotationLine> lines, IReadOnlySet<Guid> basketLineIds)
    {
        ManualBasketLineChoice[] choices = [new(Line: null), .. QuotationOrganization.OrderLines(project, lines)
            .Select(line => new ManualBasketLineChoice(line, basketLineIds.Contains(line.Id)))];
        return (choices, Math.Max(0, Array.FindLastIndex(choices, row => row.HasBasket)));
    }
}

public sealed class QuotationLineDisplay(QuotationLineAnalysis analysis, QuotationOrganizationSnapshot? organization = null) : ObservableObject
{
    internal static (QuotationProjectReport Report, int ResolvedDelta) ReplaceCleanedItems(QuotationProjectReport report,
        IList<QuotationLineDisplay> displayed, IReadOnlyDictionary<Guid, QuotationLineAnalysis> changes)
    {
        if (changes.Count == 0) return (report, 0);
        var lines = report.Lines.Select(line => changes.GetValueOrDefault(line.Line.Id) ?? line).ToArray();
        var resolvedDelta = 0;
        for (var index = 0; index < displayed.Count; index++)
        {
            var previous = displayed[index];
            if (!changes.TryGetValue(previous.Line.Id, out var updated)) continue;
            var row = new QuotationLineDisplay(updated, report.Project.Organization);
            if (previous.Status == "Resolvido") resolvedDelta--;
            if (row.Status == "Resolvido") resolvedDelta++;
            displayed[index] = row;
        }
        return (report with { Lines = lines }, resolvedDelta);
    }

    public string ItemNumbers => organization?.ItemNumbers(Line.Id) ?? string.Empty;
    public string GroupNumbers => organization?.GroupNumbers(Line.Id) ?? string.Empty;
    public QuotationLineAnalysis Analysis { get; private set; } = analysis;
    internal void UpdateConfirmation(QuotationLineAnalysis updated)
    {
        if (ReferenceEquals(Analysis, updated)) return;
        Analysis = updated;
        OnPropertyChanged(nameof(Analysis));
        OnPropertyChanged(nameof(Line));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(SelectedAveragePrice));
        OnPropertyChanged(nameof(SelectedAveragePriceText));
    }
    public QuotationLine Line => Analysis.Line;
    public string Description => Line.EffectiveDisplayName;
    public string TechnicalDescription => Line.Description;
    public string CatalogCode => Line.CatalogSelection?.Label ?? string.Empty;
    public string CatalogStatus => Line.CatalogSelection is { IsActive: false }
        ? "Código inativo — substitua a seleção"
        : Line.CatalogSelection?.Description ?? "Sem código atribuído";
    public string SearchText => Line.SearchText;
    public string RestrictiveSearchText => Line.PromptSet?.RestrictiveText ?? Line.SearchText;
    public string IntermediateSearchText => Line.PromptSet?.IntermediateText ?? string.Empty;
    public string BroadSearchText => Line.PromptSet?.BroadText ?? string.Empty;
    public string ActivePromptLevel => Line.PromptSet?.ActiveLevel switch
    {
        PromptMatchLevel.Intermediate => "Intermediário",
        PromptMatchLevel.Broad => "Amplo",
        _ => "Restritivo"
    };
    public int ContractsAtActiveLevel => Line.PromptSet?.ContractsAtActiveLevel ?? 0;
    public decimal? RequestedQuantity => Line.RequestedQuantity > 0
        ? Line.RequestedQuantity
        : null;
    public string RequestedUnit => Line.RequestedUnit;
    public int CollectedCount => Analysis.CollectedCount;
    public int EligibleCount => Analysis.EligibleCount;
    public int DuplicateCount => Analysis.DuplicateCount;
    public int RejectedCount => Analysis.RejectedCount;
    public int BasketCount => Analysis.Baskets.Count;
    public int BasketPoolCount => Analysis.BasketPoolCount;
    public int RequestedBasketSize => Line.RequestedBasketSize;
    public decimal? EstimatedUnitPrice => Line.EstimatedUnitPrice;
    public decimal? EstimatedTotalPrice => Line.EstimatedTotalPrice;
    public string EstimateStage => Line.EstimateStage switch
    {
        EstimateResolutionStage.Within25Percent => "Estimativa ±25%",
        EstimateResolutionStage.Within50Percent => "Estimativa ±50%",
        EstimateResolutionStage.Unrestricted => "Sem faixa",
        _ => "Não utilizada"
    };
    public int ContractsExamined => Line.SearchCheckpoint.ContractsExamined;
    public int BatchesCompleted => Line.SearchCheckpoint.BatchesCompleted;
    public int SampleVersion => Line.SampleVersion;
    public DateTimeOffset? SampledAt => Line.SampleVersion == 0 ? null : Line.SampledAt;
    public string WeightSummary => Line.Weights.ToString();
    public string Status => Analysis.CollectedCount == 0
        ? "Aguardando preços"
        : Line.SelectionConfirmed && Analysis.SelectedBasket is { } selected
        ? selected.AdoptedPrice <= 0m
            ? "Sem preços válidos"
            : selected.IsIncomplete || !selected.IsValid || selected.MaximumDeviationPercent > 25m
            ? "Resolvido com ressalva"
            : "Resolvido"
        : Analysis.Baskets.Count == 0
            ? "Sem cesta válida"
            : Line.SelectedBasketKey is not null && Analysis.SelectedBasket is not null
                ? "Requer reconfirmação"
                : Line.SelectedBasketKey is not null
                    ? "Escolha anterior inválida"
                    : "Aguardando escolha";
    public decimal? SelectedAveragePrice => Analysis.SelectedBasket is { AdoptedPrice: > 0m } basket
        ? basket.AdoptedPrice
        : null;
    public string SelectedAveragePriceText => SelectedAveragePrice?.ToString($"C{Analysis.PriceDecimalPlaces}") ?? string.Empty;
    public string EstimatedUnitPriceText => EstimatedUnitPrice?.ToString($"C{Analysis.PriceDecimalPlaces}") ?? string.Empty;
    public string AutomationStatus => Line.AutomationState switch
    {
        QuotationAutomationItemState.Manual => "Manual",
        QuotationAutomationItemState.Pending => "Pendente",
        QuotationAutomationItemState.Running => "Executando",
        QuotationAutomationItemState.Completed => "Concluído",
        QuotationAutomationItemState.Insufficient => "Insuficiente",
        QuotationAutomationItemState.Failed => "Falha",
        QuotationAutomationItemState.CompletedWithWarning => "Concluído com ressalva",
        QuotationAutomationItemState.TimeExpired => "Prazo encerrado",
        _ => Line.AutomationState.ToString()
    };
    public string AutomationMessage => Line.AutomationMessage;
}

public sealed class QuotationBasketDisplay(QuotationBasket source, bool wasPreviouslySelected = false, int priceDecimalPlaces = 2) : ObservableObject
{
    public QuotationBasket Source { get; } = source;
    private bool _wasPreviouslySelected = wasPreviouslySelected;
    public bool WasPreviouslySelected
    {
        get => _wasPreviouslySelected;
        internal set
        {
            if (SetProperty(ref _wasPreviouslySelected, value)) OnPropertyChanged(nameof(Tags));
        }
    }
    public string Key => Source.Key;
    public decimal AveragePrice => Source.AveragePrice;
    public decimal AdoptedPrice => Source.AdoptedPrice;
    public string AggregationMethod => Source.AggregationMethod == QuotationAggregationMethod.Median
        ? "Mediana"
        : "Média";
    public decimal MinimumPrice => Source.MinimumPrice;
    public decimal MaximumPrice => Source.MaximumPrice;
    public string AdoptedPriceText => AdoptedPrice > 0m
        ? AdoptedPrice.ToString($"C{priceDecimalPlaces}")
        : "Sem preços válidos";
    public string MinimumPriceText => MinimumPrice.ToString($"C{priceDecimalPlaces}");
    public string MaximumPriceText => MaximumPrice.ToString($"C{priceDecimalPlaces}");
    public decimal MaximumDeviationPercent => Source.MaximumDeviationPercent;
    public decimal Score => Source.Score;
    public string Type => Source.IsManual ? "Manual" : "Automática";
    public string Name => Source.IsManual ? Source.Name : string.Empty;
    public string Status => AdoptedPrice <= 0m ? "Sem preços válidos" : Source.VisualState switch
    {
        QuotationBasketVisualState.AutomaticRegular when Source.References.Count == 2 => "Resolvida com ressalva",
        QuotationBasketVisualState.AutomaticRegular when Source.IsIncomplete => "Reduzida",
        QuotationBasketVisualState.AutomaticRegular => "Regular",
        QuotationBasketVisualState.AutomaticHighDispersion when Source.References.Count == 2 => "Resolvida com ressalva",
        QuotationBasketVisualState.AutomaticHighDispersion => "Desvio > 25%",
        QuotationBasketVisualState.ManualIncomplete => "Incompleta",
        QuotationBasketVisualState.ManualRegular => "Regular",
        QuotationBasketVisualState.ManualInvalid => "Com ressalva",
        _ => string.Empty
    };
    public string ValidationMessage => Source.ValidationMessage;
    public int ReferenceCount => Source.References.Count;
    public string Background => Source.VisualState switch
    {
        QuotationBasketVisualState.AutomaticRegular => "#EAF7EE",
        QuotationBasketVisualState.AutomaticHighDispersion => "#FDECEC",
        QuotationBasketVisualState.ManualIncomplete or QuotationBasketVisualState.ManualRegular => "#EAF2FF",
        QuotationBasketVisualState.ManualInvalid => "#F3EAFB",
        _ => "Transparent"
    };
    public string Tags
    {
        get
        {
            var tags = new List<string>();
            if (Source.IsRecommended) tags.Add("Recomendada");
            if (Source.IsCheapest) tags.Add("Mais barata");
            if (Source.IsMostExpensive) tags.Add("Mais cara");
            if (Source.IsManual) tags.Add(Source.Name);
            if (WasPreviouslySelected) tags.Add("Escolhida anteriormente");
            return string.Join(" · ", tags);
        }
    }
}

public sealed class QuotationReferenceDisplay(QuotationReference source)
{
    public QuotationReference Source { get; } = source;
    public string SupplierName => Source.SupplierName;
    public string Id => Source.Id;
    public string SupplierTaxId => Source.SupplierTaxId;
    public decimal UnitPrice => Source.UnitPrice;
    public string ItemDescription => Source.ItemDescription;
    public string ItemUnit => Source.ItemUnit;
    public decimal? HomologatedQuantity => Source.HomologatedQuantity;
    public string Municipality => Source.Municipality;
    public string Uf => Source.Uf;
    public DateTimeOffset? PublicationDate => Source.PublicationDate;
    public string PortalUrl => Source.PortalUrl;
    public string MunicipalityRegion => string.IsNullOrWhiteSpace(Source.Uf)
        ? Source.Municipality
        : $"{Source.Municipality}/{Source.Uf}";
    public DateOnly? ResultDate => Source.ResultDate;
    public decimal AdequacyTotal => Source.Adequacy.Total;
    public decimal DescriptionScore => Source.Adequacy.DescriptionScore;
    public decimal UnitScore => Source.Adequacy.UnitScore;
    public decimal QuantityScore => Source.Adequacy.QuantityScore;
    public decimal ProximityScore => Source.Adequacy.ProximityScore;
    public decimal RecencyScore => Source.Adequacy.RecencyScore;
    public string State => Source.State switch
    {
        QuotationReferenceState.Eligible => "Elegível",
        QuotationReferenceState.Duplicate => "Duplicada",
        _ => "Descartada"
    };
    public string Explanation => $"{Source.StateReason} {Source.Adequacy.Explanation}";
    public string PromptLevel => Source.MatchedPromptLevel switch
    {
        PromptMatchLevel.Restrictive => "Restritivo",
        PromptMatchLevel.Intermediate => "Intermediário",
        PromptMatchLevel.Broad => "Amplo",
        _ => string.Empty
    };
    public string SourceLabel => Source.Source == QuotationReferenceSource.InternetIncisoIII
        ? "Inciso III"
        : "Inciso II";
    public string DisplayTitle =>
        $"{SourceLabel} · {SupplierName} · {UnitPrice:C4} · {ItemDescription}";
}

public sealed class QuotationPriceDisplayRow(
    QuotationReference source,
    bool isInSelectedBasket,
    decimal conversionFactor = 1m,
    decimal? effectiveUnitPrice = null,
    int priceDecimalPlaces = 2,
    decimal? priceDivisor = null) : ObservableObject, IPriceHighlightRow
{
    private bool _isInSelectedBasket = isInSelectedBasket;
    private bool _isValidInSelection;
    private bool _isValidInMarkedGroup;

    public QuotationReference Source { get; } = source;
    public QuotationReferenceDisplay ReferenceDisplay => new(Source);
    public string Id => Source.Id;
    public string SourceLabel => Source.Source == QuotationReferenceSource.InternetIncisoIII
        ? "Inciso III"
        : "Inciso II";
    public DateTimeOffset? PublicationDate => Source.PublicationDate;
    public DateOnly? ResultDate => Source.ResultDate;
    public string Uf => Source.Uf;
    public string Description => Source.ItemDescription;
    public string Unit => Source.ItemUnit;
    public decimal? Quantity => Source.HomologatedQuantity ?? Source.ItemRequestedQuantity;
    public string SupplierTaxId => Source.SupplierTaxId;
    public string SupplierName => Source.SupplierName;
    public decimal UnitPrice => Source.UnitPrice;
    public decimal ConversionFactor { get; } = conversionFactor;
    public decimal? PriceDivisor { get; } = priceDivisor;
    public string PriceDivisorInput
    {
        get
        {
            if (PriceDivisor is { } divisor) return divisor.ToString("0.######");
            if (ConversionFactor <= 0) return string.Empty;
            var inverse = 1m / ConversionFactor;
            if (inverse <= 0 || inverse > long.MaxValue / 1_000_000m ||
                inverse * 1_000_000m != decimal.Truncate(inverse * 1_000_000m) ||
                inverse * ConversionFactor != 1m) return string.Empty;
            return inverse.ToString("0.######");
        }
    }
    public string PriceMultiplierInput => PriceDivisor is null or 1m ? ConversionFactor.ToString("0.######") : string.Empty;
    public string PriceConversionText => PriceDivisor switch
    {
        null when ConversionFactor != 1m => $"× {ConversionFactor:0.######}",
        { } divisor when divisor != 1m => $"÷ {divisor:0.######}",
        _ => "1"
    };
    public string PriceDivisorPrompt => PriceDivisorInput.Length > 0
        ? "Dividir o preço original por (positivo, até seis casas decimais):"
        : $"Conversão existente: multiplicar por {ConversionFactor:0.######}. " +
          "Informe um novo divisor positivo (até seis casas decimais) ou cancele para preservar o cálculo.";
    public decimal EffectiveUnitPrice { get; } = effectiveUnitPrice ??
        QuotationMoney.EffectivePrice(source.UnitPrice, conversionFactor, priceDivisor, priceDecimalPlaces);
    public decimal? HighlightPrice => EffectiveUnitPrice;
    public bool IsMarkedForHighlight => IsInSelectedBasket;
    public bool IsValidInSelection
    {
        get => _isValidInSelection;
        set => SetProperty(ref _isValidInSelection, value);
    }
    public bool IsValidInMarkedGroup
    {
        get => _isValidInMarkedGroup;
        set => SetProperty(ref _isValidInMarkedGroup, value);
    }
    public string EffectiveUnitPriceText => EffectiveUnitPrice.ToString($"C{priceDecimalPlaces}");
    public string State => Source.State switch
    {
        QuotationReferenceState.Eligible => "Elegível",
        QuotationReferenceState.Duplicate => "Duplicada",
        _ => "Descartada"
    };
    public QuotationReferenceState StateKind => Source.State;
    public decimal AdequacyTotal => Source.Adequacy.Total;
    public decimal DescriptionScore => Source.Adequacy.DescriptionScore;
    public decimal UnitScore => Source.Adequacy.UnitScore;
    public decimal QuantityScore => Source.Adequacy.QuantityScore;
    public decimal ProximityScore => Source.Adequacy.ProximityScore;
    public decimal RecencyScore => Source.Adequacy.RecencyScore;
    public string PromptLevel => Source.MatchedPromptLevel switch
    {
        PromptMatchLevel.Restrictive => "Restritivo",
        PromptMatchLevel.Intermediate => "Intermediário",
        PromptMatchLevel.Broad => "Amplo",
        _ => "Personalizado"
    };
    public string Explanation => $"{Source.StateReason} {Source.Adequacy.Explanation}".Trim();
    public string Municipality => Source.Municipality;
    public string PortalUrl => Source.PortalUrl;

    public bool IsInSelectedBasket
    {
        get => _isInSelectedBasket;
        set
        {
            if (SetProperty(ref _isInSelectedBasket, value))
            {
                if (!value) IsValidInMarkedGroup = false;
                OnPropertyChanged(nameof(IsMarkedForHighlight));
            }
        }
    }
}
