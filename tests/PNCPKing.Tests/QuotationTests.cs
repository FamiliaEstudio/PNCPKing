using ClosedXML.Excel;
using PNCPKing.App.ViewModels;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;

namespace PNCPKing.Tests;

public sealed class QuotationTests
{
    private static readonly DateOnly Today = new(2026, 7, 21);

    [Fact]
    public async Task QuotationEditsWaitForTheSharedBackgroundWriter()
    {
        await using var database = await TestDatabase.CreateAsync();
        var connections = new SqliteConnectionFactory(database.Repository.DatabasePath);
        var quotations = new SqliteQuotationRepository(connections);

        Task<QuotationProject> create;
        await using (var background = await connections.WorkCoordinator.EnterWriterAsync(SqliteWorkPriority.Background))
        {
            create = quotations.CreateProjectAsync("Cotação durante atualização");
            Assert.False(create.IsCompleted);
        }
        var project = await create.WaitAsync(TimeSpan.FromSeconds(10));

        Task rename;
        await using (var background = await connections.WorkCoordinator.EnterWriterAsync(SqliteWorkPriority.Background))
        {
            rename = quotations.RenameProjectAsync(project.Id, "Cotação editada");
            Assert.False(rename.IsCompleted);
        }
        await rename.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Cotação editada", Assert.Single(await quotations.GetProjectsAsync()).Name);

        Task delete;
        await using (var background = await connections.WorkCoordinator.EnterWriterAsync(SqliteWorkPriority.Background))
        {
            delete = quotations.DeleteProjectAsync(project.Id);
            Assert.False(delete.IsCompleted);
        }
        await delete.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(await quotations.GetProjectsAsync());
    }

    [Fact]
    public async Task AlphabeticalItems_PersistFollowVisibleNamesAndKeepAutomationOrder()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var quotations = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await quotations.CreateProjectAsync("Ordem dos itens");
        var zebra = await quotations.CreateLineAsync(project.Id, new("Zebra", 1m, "unidade", null, null));
        var firstWater = await quotations.CreateLineAsync(project.Id, new("Água", 1m, "unidade", null, null));
        var banana = await quotations.CreateLineAsync(project.Id, new("Banana", 1m, "unidade", null, null));
        var secondWater = await quotations.CreateLineAsync(project.Id, new("Água", 1m, "unidade", null, null));
        Assert.Equal([zebra.Line.Id, firstWater.Line.Id, banana.Line.Id, secondWater.Line.Id],
            (await quotations.GetAnalysesAsync(project.Id)).Select(value => value.Line.Id));

        await quotations.SetProjectAlphabeticalOrderAsync(project.Id);
        var reopened = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath), new QuotationAnalyzer(Today));
        Assert.True(Assert.Single(await reopened.GetProjectsAsync()).SortItemsAlphabetically);
        Assert.Equal([firstWater.Line.Id, secondWater.Line.Id, banana.Line.Id, zebra.Line.Id],
            (await reopened.GetAnalysesAsync(project.Id)).Select(value => value.Line.Id));
        Assert.Equal([zebra.Line.Id, firstWater.Line.Id, banana.Line.Id, secondWater.Line.Id],
            (await repository.GetLinesAsync(project.Id)).Select(value => value.Id));

        await repository.RenameLineDisplayNameAsync(zebra.Line.Id, "Abacate");
        var amora = await quotations.CreateLineAsync(project.Id, new("Amora", 1m, "unidade", null, null));
        var report = await reopened.GetReportAsync(project.Id);
        Assert.Equal([zebra.Line.Id, firstWater.Line.Id, secondWater.Line.Id, amora.Line.Id, banana.Line.Id],
            report.Lines.Select(value => value.Line.Id));

        var path = Path.Combine(database.Directory, "alfabetica.xlsx");
        await new QuotationWorkbookService().ExportAsync(path, report, "Responsável");
        using var workbook = new XLWorkbook(path);
        var titles = workbook.Worksheet(1).Column(2).CellsUsed()
            .Select(cell => cell.GetString())
            .Where(value => value.StartsWith("Item ", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(["Item 1 - Abacate", "Item 2 - Água", "Item 3 - Água", "Item 4 - Amora", "Item 5 - Banana"], titles);

        var evidencePath = Path.Combine(database.Directory, "alfabetica.pdf");
        await new QuotationEvidenceExportService(null!, null!, null!).ExportAsync(evidencePath, report);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(evidencePath);
        Assert.Equal(6, pdf.NumberOfPages);
        var expectedPagePath = Path.Combine(database.Directory, "ultima-pagina.pdf");
        using (var expectedWriter = new EvidencePdfWriter())
        {
            expectedWriter.AddTextPage("Item 5 — Banana",
                ["Nenhum preço foi exportado; não há documentos para pesquisar."]);
            expectedWriter.Save(expectedPagePath);
        }
        using var expectedPdf = UglyToad.PdfPig.PdfDocument.Open(expectedPagePath);
        Assert.Equal(Assert.Single(expectedPdf.GetPage(1).GetImages()).RawBytes.ToArray(),
            Assert.Single(pdf.GetPage(6).GetImages()).RawBytes.ToArray());
    }

    public static TheoryData<string, decimal, string> InvalidManualLineInputs => new()
    {
        { "", 1m, "unidade" },
        { "Café", -1m, "" }
    };

    [Fact]
    public void WeightSlider_RebalancesOtherComponentsAndAlwaysTotalsOneHundred()
    {
        var weights = AdequacyWeights.Default.Rebalance(AdequacyWeightComponent.Proximity, 40);

        Assert.Equal(new AdequacyWeights(35, 14, 7, 40, 4), weights);
        Assert.Equal(100, weights.Total);
    }

    [Fact]
    public async Task ManualLine_CanStartWithoutPricesAndIsReadyForItemSearch()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Material escolar");
        var input = new QuotationLineInput("Papel sulfite", 20m, "resma", null, null);

        var first = await service.CreateLineAsync(project.Id, input);
        var second = await service.CreateLineAsync(project.Id, input);
        var lines = await repository.GetLinesAsync(project.Id);

        Assert.Equal(2, lines.Count);
        Assert.True(lines[0].DisplayOrder < lines[1].DisplayOrder);
        Assert.Equal(0, first.Line.SampleVersion);
        Assert.Equal(QuotationAutomationItemState.Manual, first.Line.AutomationState);
        Assert.Null(first.Line.AutomationRunId);
        Assert.Equal("Papel sulfite", first.Line.SearchText);
        Assert.Equal("Papel sulfite", first.Line.PromptSet?.RestrictiveText);
        Assert.Equal(AdequacyWeights.Default, first.Line.Weights);
        Assert.Equal(3, first.Line.RequestedBasketSize);
        Assert.Empty(first.References);
        Assert.Empty(first.Baskets);
        Assert.Empty(await repository.GetReferencesAsync(first.Line.Id));
        Assert.Empty(await repository.GetManualBasketsAsync(first.Line.Id));

        var display = new QuotationLineDisplay(first);
        Assert.Equal("Aguardando preços", display.Status);
        Assert.Null(display.SampledAt);
        Assert.Equal(0, display.SampleVersion);
        Assert.Equal(first.Line.Description, second.Line.Description);
    }

    [Theory]
    [MemberData(nameof(InvalidManualLineInputs))]
    public async Task ManualLine_RequiresDescriptionAndNonNegativeQuantity(
        string description,
        decimal quantity,
        string unit)
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Validação");

        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.CreateLineAsync(
            project.Id,
            new QuotationLineInput(description, quantity, unit, null, null)));

        Assert.Empty(await repository.GetLinesAsync(project.Id));
    }

    [Fact]
    public async Task ManualLine_AllowsMissingQuantityAndUnit()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Cadastro incompleto");

        var created = await service.CreateLineAsync(
            project.Id,
            new QuotationLineInput("Café", 0m, "", null, null));

        Assert.Equal(0m, created.Line.RequestedQuantity);
        Assert.Equal(string.Empty, created.Line.RequestedUnit);
        Assert.Null(new QuotationLineDisplay(created).RequestedQuantity);
        Assert.Empty(created.References);
        Assert.Empty(created.Baskets);
    }

    [Fact]
    public void MissingRequestedQuantityAndUnit_UseNeutralAdequacyScores()
    {
        var analyzer = new QuotationAnalyzer(Today);

        var scored = analyzer.ScoreReference(
            Line("Café torrado", 0m, ""),
            Reference("optional", "c1", "11222333000181", 100m));

        Assert.Equal(QuotationReferenceState.Eligible, scored.State);
        Assert.Equal(10m, scored.Adequacy.UnitScore);
        Assert.Equal(5m, scored.Adequacy.QuantityScore);
        Assert.Contains("não identificada", scored.Adequacy.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManualLine_MissingProjectRollsBackAndFirstPriceCreatesItsSampleAndBasket()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var input = new QuotationLineInput("Café", 10m, "pacote", null, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateLineAsync(Guid.NewGuid(), input));

        var project = await service.CreateProjectAsync("Compra mensal");
        var created = await service.CreateLineAsync(project.Id, input);
        Assert.Equal(0, created.Line.DisplayOrder);
        var saved = await service.SaveManualBasketAsync(
            project.Id,
            created.Line.Id,
            input,
            null,
            "Cesta 1",
            [Row("c1", "11222333000181", 98m)]);

        Assert.Equal(created.Line.Id, saved.Analysis.Line.Id);
        Assert.Equal(created.Line.Description, saved.Analysis.Line.Description);
        Assert.Equal(created.Line.RequestedQuantity, saved.Analysis.Line.RequestedQuantity);
        Assert.Equal(created.Line.RequestedUnit, saved.Analysis.Line.RequestedUnit);
        Assert.Equal(1, saved.Analysis.Line.SampleVersion);
        Assert.Single(saved.Analysis.References);
        Assert.Single(saved.Basket.ReferenceIds);
        Assert.Contains(saved.Analysis.Baskets, basket => basket.ManualBasketId == saved.Basket.Id);
    }

    [Fact]
    public void HigherProximityWeight_ChangesIndexButNotEligibility()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 100m, "pacote") with
        {
            Weights = new AdequacyWeights(30, 10, 10, 45, 5)
        };
        var far = analyzer.ScoreReference(
            line,
            Reference("far", "c1", "11222333000181", 35m) with
            {
                Municipality = "Seberi",
                Uf = "RS",
                DistanceFromRibeiraoKilometers = null
            });
        var local = analyzer.ScoreReference(line, Reference("local", "c2", "60701190000104", 35m));

        Assert.Equal(0m, far.Adequacy.ProximityScore);
        Assert.Equal(55m, far.Adequacy.Total);
        Assert.Equal(QuotationReferenceState.Eligible, far.State);
        Assert.Equal(45m, local.Adequacy.ProximityScore);
        Assert.Equal(100m, local.Adequacy.Total);
        Assert.Equal(QuotationReferenceState.Eligible, local.State);
    }

    [Theory]
    [InlineData("11.222.333/0001-81")]
    [InlineData("12.ABC.345/01DE-35")]
    public void CnpjValidation_AcceptsNumericAndNewAlphanumericFormats(string cnpj)
    {
        Assert.True(QuotationAnalyzer.IsValidCnpj(cnpj));
    }

    [Fact]
    public void GenericUnit_UsesPackageAndMeasureFromDescription()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café torrado e moído pacote de 500 g", 100m, "pacote");
        var reference = Reference(
            "ref",
            "contract",
            "11222333000181",
            40m,
            "Café torrado e moído, embalagem pacote 500 g",
            "UNIDADE",
            100m);

        var scored = analyzer.ScoreReference(line, reference);

        Assert.Equal(QuotationReferenceState.Eligible, scored.State);
        Assert.Equal(18m, scored.Adequacy.UnitScore);
        Assert.Contains("inferida", scored.Adequacy.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Termos coincidentes", scored.Adequacy.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ausentes", scored.Adequacy.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IncompatiblePackageMeasure_IsInformativeAndDoesNotRejectPrice()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café pacote de 500 g", 10m, "pacote");

        var scored = analyzer.ScoreReference(
            line,
            Reference("ref", "contract", "11222333000181", 40m, "Café pacote de 250 g", "pacote", 10m));

        Assert.Equal(QuotationReferenceState.Eligible, scored.State);
        Assert.Contains("informativo", scored.StateReason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("divergente", scored.StateReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClearCoffeeReferences_WithDifferentPurchaseQuantities_FormABasket()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 5000m, "pacote");
        var result = analyzer.Analyze(line, [
            Reference(
                "galeti",
                "c1",
                "42386723000110",
                35.49m,
                "CAFÉ TORRADO E MOIDO PCT DE 500G",
                "PACOTE (PAC)",
                5m) with
            {
                Municipality = "Seberi",
                Uf = "RS",
                DistanceFromRibeiraoKilometers = null
            },
            Reference(
                "sete-barras",
                "c2",
                "05244997000149",
                33.59m,
                "CAFÉ 500GR",
                "PACOTE",
                69m) with
            {
                Municipality = "Sete Barras",
                DistanceFromRibeiraoKilometers = null
            },
            Reference(
                "sao-paulo",
                "c3",
                "08824503000193",
                34.37m,
                "Café apresentação: torrado moído, intensidade: média, tipo: tradicional, empacotamento: vácuo, prazo validade mínimo: 12 meses, característica adicional: blend arábica e conilon",
                "Pacote 500 G",
                1500m) with
            {
                Municipality = "São Paulo",
                DistanceFromRibeiraoKilometers = null
            }
        ]);

        Assert.Equal(3, result.EligibleCount);
        Assert.All(result.References, reference => Assert.Equal(50m, reference.Adequacy.DescriptionScore));
        Assert.Equal([2m, 4m, 8m], result.References.Select(reference => reference.Adequacy.QuantityScore).Order().ToArray());
        Assert.Single(result.Baskets);
        Assert.InRange(result.Baskets[0].AveragePrice, 34.48m, 34.49m);
    }

    [Fact]
    public void CompactGramNotation_IsEquivalentToSpacedGramNotation()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var scored = analyzer.ScoreReference(
            Line("Café 500 g", 10m, "pacote"),
            Reference(
                "compact-measure",
                "contract",
                "11222333000181",
                34m,
                "CAFÉ 500GR",
                "PACOTE",
                10m));

        Assert.Equal(QuotationReferenceState.Eligible, scored.State);
        Assert.Equal(50m, scored.Adequacy.DescriptionScore);
    }

    [Fact]
    public void BasketDispersion_IsInformativeEvenAboveTwentyFivePercent()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café torrado", 100m, "pacote");
        var exact = analyzer.Analyze(line, [
            Reference("a", "c1", "11222333000181", 100m, quantity: 100m),
            Reference("b", "c2", "60701190000104", 100m, quantity: 100m),
            Reference("c", "c3", "33000167000101", 125m, quantity: 100m)
        ]);
        var above = analyzer.Analyze(line, [
            Reference("d", "c4", "11222333000181", 100m, quantity: 100m),
            Reference("e", "c5", "60701190000104", 100m, quantity: 100m),
            Reference("f", "c6", "33000167000101", 125.01m, quantity: 100m)
        ]);

        Assert.Single(exact.Baskets);
        Assert.Equal(25m, exact.Baskets[0].MaximumDeviationPercent);
        Assert.Equal(QuotationBasketVisualState.AutomaticRegular, exact.Baskets[0].VisualState);
        Assert.True(exact.Baskets[0].IsValid);
        Assert.Single(above.Baskets);
        Assert.True(above.Baskets[0].MaximumDeviationPercent > 25m);
        Assert.Equal(QuotationBasketVisualState.AutomaticHighDispersion, above.Baskets[0].VisualState);
        Assert.True(above.Baskets[0].IsValid);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    public async Task HydrometerBasket_UsesTheSameDeviationAsExcel(
        bool manual, bool medication, int conversionFactor)
    {
        await using var database = await TestDatabase.CreateAsync();
        var project = new QuotationProject(
            Guid.NewGuid(), "Hidrômetros", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            IsMedication = medication
        };
        var line = Line("Hidrômetro blindagem", 0m, "");
        var divisor = medication ? 100m : 1m;
        decimal[] prices = [64.90m, 65m, 83.90m];
        var references = prices.Select((price, index) => Reference(
            $"hydrometer-{index}", $"contract-{index}", "11222333000181",
            price / divisor / conversionFactor, "Hidrômetro blindagem")).ToArray();
        var manualBasket = Manual(line, "Hidrômetros", references.Select(value => value.Id).ToArray()) with
        {
            ConversionFactors = references.ToDictionary(value => value.Id, _ => (decimal)conversionFactor)
        };
        var analysis = new QuotationAnalyzer(Today).Analyze(
            line, references, manual ? [manualBasket] : [], project.PriceDecimalPlaces);
        var basket = Assert.Single(analysis.Baskets, value => value.IsManual == manual);
        analysis = Confirm(analysis, basket);

        Assert.InRange(basket.MaximumDeviationPercent, 29.1762m, 29.1763m);
        Assert.Equal(manual ? QuotationBasketVisualState.ManualInvalid :
            QuotationBasketVisualState.AutomaticHighDispersion, basket.VisualState);
        Assert.Equal("Resolvido com ressalva", new QuotationLineDisplay(analysis).Status);

        var path = Path.Combine(database.Directory, "hidrometros.xlsx");
        await new QuotationWorkbookService().ExportAsync(
            path, new QuotationProjectReport(project, [analysis]), "Responsável");
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Assert.Equal(prices.Select(price => price / divisor),
            sheet.Range("F6:F8").Cells().Select(cell => cell.GetValue<decimal>()));
        Assert.Equal(64.95m / divisor, sheet.Cell("G8").GetValue<decimal>());
        Assert.Equal(basket.MaximumDeviationPercent,
            sheet.Cell("H8").GetValue<decimal>() * 100m, 8);
        Assert.Equal("EXCESSIVO", sheet.Cell("I8").GetString());
        Assert.Equal("VÁLIDO", sheet.Cell("I6").GetString());
        Assert.Equal("VÁLIDO", sheet.Cell("I7").GetString());
        Assert.Equal(64.95m / divisor, basket.AdoptedPrice);
        Assert.Equal(basket.AdoptedPrice, sheet.Cell("C9").GetValue<decimal>());
        Assert.Equal(basket.AdoptedPrice,
            workbook.Worksheet("Referências").Cell("W4").GetValue<decimal>());
        Assert.Equal(basket.MaximumDeviationPercent,
            workbook.Worksheet("Referências").Cell("X4").GetValue<decimal>(), 8);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BasketDeviation_MatchesExcelAtBothInclusiveLimits(bool lowerLimit, bool medication)
    {
        await using var database = await TestDatabase.CreateAsync();
        var project = new QuotationProject(
            Guid.NewGuid(), "Limites", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            IsMedication = medication
        };
        var divisor = medication ? 100m : 1m;
        // A média dos demais é 1,005 no limite superior: truncar para 1,00
        // é necessário para obter exatamente 25%, como na planilha.
        decimal[] prices = lowerLimit ? [0.75m, 1m, 1m] : [1m, 1.01m, 1.25m];
        var analysis = new QuotationAnalyzer(Today).Analyze(
            Line("Café", 1m, "pacote"), prices.Select((price, index) => Reference(
                $"limit-{index}", $"contract-{index}", "11222333000181", price / divisor)).ToArray(),
            priceDecimalPlaces: project.PriceDecimalPlaces);
        var basket = Assert.Single(analysis.Baskets);
        Assert.Equal(25m, basket.MaximumDeviationPercent);
        Assert.Equal(QuotationBasketVisualState.AutomaticRegular, basket.VisualState);
        analysis = Confirm(analysis, basket);

        var path = Path.Combine(database.Directory, "limites.xlsx");
        await new QuotationWorkbookService().ExportAsync(
            path, new QuotationProjectReport(project, [analysis]), "Responsável");
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Assert.Equal(lowerLimit ? -0.25m : 0.25m,
            sheet.Cell(lowerLimit ? "H6" : "H8").GetValue<decimal>());
        Assert.All(sheet.Range("I6:J8").Cells(), cell => Assert.Equal("VÁLIDO", cell.GetString()));
    }

    [Fact]
    public void AutomaticBaskets_UseRequestedTargetReduceToTwoAndStopBelowTwo()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var five = analyzer.Analyze(
            Line("Café", 100m, "pacote") with { RequestedBasketSize = 5 },
            Enumerable.Range(1, 7)
                .Select(number => Reference(
                    $"r{number}",
                    $"c{number}",
                    "11222333000181",
                    95m + number))
                .ToArray());
        var reduced = analyzer.Analyze(
            Line("Café", 100m, "pacote") with { RequestedBasketSize = 10 },
            [
                Reference("a", "ca", "11222333000181", 99m),
                Reference("b", "cb", "60701190000104", 101m)
            ]);
        var insufficient = analyzer.Analyze(
            Line("Café", 100m, "pacote") with { RequestedBasketSize = 3 },
            [Reference("only", "co", "11222333000181", 100m)]);

        Assert.NotEmpty(five.Baskets);
        Assert.All(five.Baskets, basket => Assert.Equal(5, basket.References.Count));
        var reducedBasket = Assert.Single(reduced.Baskets);
        Assert.Equal(2, reducedBasket.References.Count);
        Assert.True(reducedBasket.IsIncomplete);
        Assert.Contains("reduzida", reducedBasket.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(insufficient.Baskets);
        Assert.Single(insufficient.References);
    }

    [Fact]
    public void AutomaticBaskets_AreDeterministicCuratedAndLimitedToOneHundred()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 100m, "pacote") with { RequestedBasketSize = 6 };
        var references = Enumerable.Range(1, 80)
            .Select(number => Reference(
                $"ref-{number:D3}",
                $"contract-{number:D3}",
                "11222333000181",
                70m + number))
            .ToArray();

        var first = analyzer.Analyze(line, references);
        var second = analyzer.Analyze(line, references.AsEnumerable().Reverse().ToArray());

        Assert.InRange(first.Baskets.Count, 3, QuotationAnalyzer.MaximumCuratedBaskets);
        Assert.Equal(first.Baskets.Select(basket => basket.Key), second.Baskets.Select(basket => basket.Key));
        Assert.Single(first.Baskets, basket => basket.IsRecommended);
        Assert.Single(first.Baskets, basket => basket.IsCheapest);
        Assert.Single(first.Baskets, basket => basket.IsMostExpensive);
        Assert.Equal(first.Baskets.Max(basket => basket.Score), first.Baskets.Single(basket => basket.IsRecommended).Score);
        Assert.Equal(QuotationAnalyzer.MaximumBasketPoolSize, first.BasketPoolCount);
    }

    [Fact]
    public void AutomaticBaskets_UsePromptLevelOnlyAsTieBreaker()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 100m, "pacote");
        var references = new[]
        {
            Reference("strict", "contract-1", "11222333000181", 100m) with
            {
                MatchedPromptLevel = PromptMatchLevel.Restrictive
            },
            Reference("intermediate", "contract-2", "60701190000104", 100m) with
            {
                MatchedPromptLevel = PromptMatchLevel.Intermediate
            },
            Reference("broad", "contract-3", "33000167000101", 100m) with
            {
                MatchedPromptLevel = PromptMatchLevel.Broad
            },
            Reference("legacy", "contract-4", "00360305000104", 100m)
        };

        var result = analyzer.Analyze(line, references);
        var recommended = Assert.Single(result.Baskets, basket => basket.IsRecommended);

        Assert.Equal(
            ["broad", "intermediate", "strict"],
            recommended.References.Select(reference => reference.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ManualBaskets_ClassifyIncompleteRegularAndInvalidStates()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 100m, "pacote") with
        {
            MinimumUnitPrice = 70m,
            MaximumUnitPrice = 120m
        };
        var references = new[]
        {
            Reference("a", "ca", "11222333000181", 75m),
            Reference("b", "cb", "60701190000104", 100m),
            Reference("c", "cc", "33000167000101", 125m),
            Reference("d", "cd", "00360305000104", 100m)
        };
        var definitions = new[]
        {
            Manual(line, "Incompleta", "a", "b"),
            Manual(line, "Regular", "a", "b", "d"),
            Manual(line, "Inválida", "a", "b", "c")
        };

        var analysis = analyzer.Analyze(line, references, definitions);
        var incomplete = analysis.Baskets.Single(basket => basket.Name == "Incompleta");
        var regular = analysis.Baskets.Single(basket => basket.Name == "Regular");
        var invalid = analysis.Baskets.Single(basket => basket.Name == "Inválida");

        Assert.Equal(QuotationBasketVisualState.ManualIncomplete, incomplete.VisualState);
        Assert.Equal(QuotationBasketVisualState.ManualRegular, regular.VisualState);
        Assert.Equal(QuotationBasketVisualState.ManualInvalid, invalid.VisualState);
        Assert.StartsWith("manual:", incomplete.Key, StringComparison.Ordinal);
        Assert.Contains("inelegível", invalid.ValidationMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ManualBasket_AppliesPerBasketFactorsAndMedianWithCentTruncation()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 100m, "pacote");
        var references = new[]
        {
            Reference("a", "ca", "11222333000181", 10.999m),
            Reference("b", "cb", "60701190000104", 10.02m),
            Reference("c", "cc", "33000167000101", 20.01m)
        };
        var converted = Manual(line, "Convertida", "a", "b", "c") with
        {
            AggregationMethod = QuotationAggregationMethod.Median,
            ConversionFactors = new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["a"] = 1.5m,
                ["b"] = 1m,
                ["c"] = 0.5m
            }
        };
        var unchanged = Manual(line, "Sem conversão", "a", "b", "c");

        var analysis = analyzer.Analyze(line, references, [converted, unchanged]);
        var basket = analysis.Baskets.Single(value => value.Name == "Convertida");
        var originalBasket = analysis.Baskets.Single(value => value.Name == "Sem conversão");

        Assert.Equal(QuotationAggregationMethod.Median, basket.AggregationMethod);
        Assert.Equal(16.49m, basket.PriceEntries.Single(entry => entry.Reference.Id == "a").EffectiveUnitPrice);
        Assert.Equal(10.00m, basket.PriceEntries.Single(entry => entry.Reference.Id == "c").EffectiveUnitPrice);
        Assert.Equal(10.01m, basket.AveragePrice);
        Assert.Equal(10.01m, basket.MedianPrice);
        Assert.Equal(10.01m, basket.AdoptedPrice);
        Assert.Equal(10.99m, originalBasket.PriceEntries.Single(entry => entry.Reference.Id == "a").EffectiveUnitPrice);
        Assert.Equal(10.999m, references[0].UnitPrice);
    }

    [Fact]
    public void MedianWithEvenPrices_TruncatesInsteadOfRounding()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café", 100m, "pacote");
        var manual = Manual(line, "Mediana", "a", "b") with
        {
            AggregationMethod = QuotationAggregationMethod.Median
        };

        var basket = analyzer.Analyze(line, [
            Reference("a", "ca", "11222333000181", 10.01m),
            Reference("b", "cb", "60701190000104", 10.02m)
        ], [manual]).Baskets.Single(value => value.IsManual);

        Assert.Equal(10.01m, basket.AveragePrice);
        Assert.Equal(10.01m, basket.MedianPrice);
        Assert.Equal(10.01m, basket.AdoptedPrice);
    }

    [Fact]
    public void BasketOrigin_IsInformativeAndDoesNotPreventCombination()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café torrado", 100m, "pacote");
        var sameSupplier = analyzer.Analyze(line, [
            Reference("a", "c1", "11222333000181", 90m),
            Reference("b", "c2", "11222333000181", 100m),
            Reference("c", "c3", "33000167000101", 110m)
        ]);
        var sameContract = analyzer.Analyze(line, [
            Reference("d", "c1", "11222333000181", 90m),
            Reference("e", "c1", "60701190000104", 100m),
            Reference("f", "c3", "33000167000101", 110m)
        ]);

        Assert.Single(sameSupplier.Baskets);
        Assert.Single(sameContract.Baskets);
    }

    [Fact]
    public void ProbableDuplicate_RemainsEligibleForUserReview()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café torrado", 100m, "pacote");
        var result = analyzer.Analyze(line, [
            Reference("best", "c1", "11222333000181", 100m, date: Today.AddDays(-5)),
            Reference("repeat", "c2", "11222333000181", 100.50m, date: Today.AddDays(-10))
        ]);

        Assert.Equal(2, result.EligibleCount);
        Assert.Equal(0, result.DuplicateCount);
        Assert.All(result.References, reference => Assert.Equal(QuotationReferenceState.Eligible, reference.State));
    }

    [Fact]
    public void OnlyPriceRangeAndDescriptionBlockQuotationEligibility()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Café torrado", 100m, "pacote") with
        {
            MinimumUnitPrice = 30m,
            MaximumUnitPrice = 50m,
            Weights = new AdequacyWeights(10, 10, 10, 65, 5)
        };
        var informativeProblems = analyzer.ScoreReference(
            line,
            Reference("info", "same", "CNPJ INVÁLIDO", 40m, "Café torrado 250 g", "caixa") with
            {
                Municipality = "Cidade distante",
                Uf = "RR",
                DistanceFromRibeiraoKilometers = null
            });
        var outsideRange = analyzer.ScoreReference(
            line,
            Reference("range", "c2", "", 60m, "Café torrado", "pacote"));
        var wrongDescription = analyzer.ScoreReference(
            line,
            Reference("description", "c3", "", 40m, "Açúcar cristal", "pacote"));

        Assert.Equal(QuotationReferenceState.Eligible, informativeProblems.State);
        Assert.Contains("informativo", informativeProblems.StateReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(QuotationReferenceState.Rejected, outsideRange.State);
        Assert.Contains("máximo", outsideRange.StateReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(QuotationReferenceState.Rejected, wrongDescription.State);
        Assert.Contains("descritiva", wrongDescription.StateReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CapturedSample_PersistsAcrossRepositoryInstancesAndRequiresReconfirmationOnUpdate()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Café escolar");
        var input = new QuotationLineInput("Café torrado", 100m, "pacote", null, null);
        var first = await service.CaptureSampleAsync(project.Id, null, input, [
            Row("c1", "11222333000181", 90m),
            Row("c2", "60701190000104", 100m),
            Row("c3", "33000167000101", 110m)
        ]);
        await service.ConfirmBasketAsync(first, first.Baskets.Single().Key);

        var reopened = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath),
            new QuotationAnalyzer(Today));
        var restored = (await reopened.GetAnalysesAsync(project.Id)).Single();
        Assert.True(restored.Line.SelectionConfirmed);
        Assert.All(restored.References, reference =>
        {
            Assert.Equal("Sertãozinho", reference.SupplierMunicipality);
            Assert.Equal("SP", reference.SupplierUf);
        });

        var updated = await reopened.CaptureSampleAsync(project.Id, restored.Line.Id, input, [
            Row("c1", "11222333000181", 95m),
            Row("c4", "00360305000104", 105m)
        ]);
        Assert.Equal(2, updated.Line.SampleVersion);
        Assert.False(updated.Line.SelectionConfirmed);
        Assert.Equal(4, updated.CollectedCount);
        Assert.Equal(restored.Line.SelectedBasketKey, updated.Line.SelectedBasketKey);
        Assert.NotNull(updated.SelectedBasket);
        Assert.Equal(95m, updated.References.Single(reference => reference.ContractId == "c1").UnitPrice);
    }

    [Fact]
    public async Task PriceRange_PreservesTheSnapshotAndMarksOutsideReferencesAsRejected()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Faixa posterior");

        var analysis = await service.CaptureSampleAsync(
            project.Id,
            null,
            new QuotationLineInput("Café torrado", 100m, "pacote", 95m, 105m),
            [
                Row("c1", "11222333000181", 90m),
                Row("c2", "60701190000104", 100m),
                Row("c3", "33000167000101", 110m)
            ]);
        var persisted = await repository.GetReferencesAsync(analysis.Line.Id);

        Assert.Equal(3, analysis.CollectedCount);
        Assert.Equal(3, persisted.Count);
        Assert.Equal(2, analysis.RejectedCount);
        Assert.Equal(1, analysis.EligibleCount);
        Assert.Contains(persisted, reference => reference.UnitPrice == 100m);
    }

    [Fact]
    public async Task UpdatingWeights_RecalculatesLocallyPersistsAndRequiresReconfirmation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath),
            new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Pesos configuráveis");
        var analysis = await service.CaptureSampleAsync(
            project.Id,
            null,
            new QuotationLineInput("Café", 100m, "pacote", null, null),
            [
                Row("c1", "11222333000181", 90m),
                Row("c2", "60701190000104", 100m),
                Row("c3", "33000167000101", 110m)
            ]);
        await service.ConfirmBasketAsync(analysis, analysis.Baskets.Single().Key);
        var customWeights = new AdequacyWeights(35, 14, 7, 40, 4);

        await service.UpdateWeightsAsync(analysis.Line.Id, customWeights);
        var reopened = Assert.Single(await service.GetAnalysesAsync(project.Id));

        Assert.Equal(customWeights, reopened.Line.Weights);
        Assert.False(reopened.Line.SelectionConfirmed);
        Assert.Equal(analysis.Line.SampleVersion, reopened.Line.SampleVersion);
    }

    [Fact]
    public async Task ManualBasket_SaveWritesOnlyChangedReferencesAndPreservesDivisors()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Gravação incremental");
        var input = new QuotationLineInput("Café", 100m, "pacote", null, null);
        var rows = new[] { Row("c1", "11222333000181", 98m), Row("c2", "60701190000104", 100m),
            Row("c3", "33000167000101", 102m) };
        var saved = await service.SaveManualBasketAsync(project.Id, null, input, null, "Manual", rows);
        var lineId = saved.Analysis.Line.Id;
        var firstId = saved.Basket.ReferenceIds[0];
        var secondId = saved.Basket.ReferenceIds[1];
        await repository.SetManualBasketConversionFactorAsync(saved.Basket.Id, secondId, 0.333333m);
        await repository.SetManualBasketPriceDivisorAsync(saved.Basket.Id, firstId, 3m);
        await repository.SetManualBasketAggregationMethodAsync(saved.Basket.Id, QuotationAggregationMethod.Median);

        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={database.Repository.DatabasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE reference_write_audit(id TEXT NOT NULL);
            CREATE TRIGGER audit_reference_insert AFTER INSERT ON quotation_references
                BEGIN INSERT INTO reference_write_audit VALUES(NEW.id); END;
            CREATE TRIGGER audit_reference_update AFTER UPDATE ON quotation_references
                BEGIN INSERT INTO reference_write_audit VALUES(NEW.id); END;
            """;
        await command.ExecuteNonQueryAsync();

        var expanded = await service.SaveManualBasketAsync(project.Id, lineId, input, saved.Basket.Id,
            saved.Basket.Name, [rows[1], Row("c4", "11111111000191", 104m)]);
        command.CommandText = "SELECT COUNT(*) FROM reference_write_audit;";
        Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
        Assert.Equal(4, (await repository.GetReferencesAsync(lineId)).Count);
        Assert.Equal(4, expanded.Basket.ReferenceIds.Count);
        Assert.Equal(0.333333m, expanded.Basket.ConversionFactors[secondId]);
        Assert.Equal(3m, expanded.Basket.PriceDivisors[firstId]);
        Assert.Equal(QuotationAggregationMethod.Median, expanded.Basket.AggregationMethod);

        command.CommandText = "DELETE FROM reference_write_audit;";
        await command.ExecuteNonQueryAsync();
        var repeated = await service.SaveManualBasketAsync(project.Id, lineId, input, saved.Basket.Id,
            saved.Basket.Name, [rows[1], Row("c4", "11111111000191", 104m)]);
        command.CommandText = "SELECT COUNT(*) FROM reference_write_audit;";
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        Assert.Equal(4, repeated.Basket.ReferenceIds.Count);

        await service.SaveManualBasketAsync(project.Id, lineId, input, saved.Basket.Id,
            saved.Basket.Name, [Row("c4", "11111111000191", 106m)]);
        command.CommandText = "SELECT COUNT(*) FROM reference_write_audit;";
        Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
        Assert.Equal(106m, (await repository.GetReferencesAsync(lineId)).Single(value => value.ContractId == "c4").UnitPrice);

        var updated = await service.SaveManualBasketAsync(project.Id, lineId,
            input with { Weights = new AdequacyWeights(40, 20, 10, 25, 5), MinimumUnitPrice = 100m },
            saved.Basket.Id, saved.Basket.Name, [rows[1]]);
        var reopened = Assert.IsType<QuotationLineAnalysis>(await service.GetAnalysisAsync(project.Id, lineId));
        Assert.Equal(updated.Analysis.References, reopened.References);
        Assert.Equal(updated.Analysis.Baskets.Select(value => value.Key), reopened.Baskets.Select(value => value.Key));
        Assert.Equal(4, reopened.References.Count);
        Assert.Equal(3m, Assert.Single(await repository.GetManualBasketsAsync(lineId)).PriceDivisors[firstId]);
    }

    [Fact]
    public async Task ManualBasket_SaveRejectsAnItemFromAnotherProjectBeforeWriting()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Origem");
        var other = await service.CreateProjectAsync("Outro projeto");
        var input = new QuotationLineInput("Café", 1m, "pacote", null, null);
        var saved = await service.SaveManualBasketAsync(project.Id, null, input, null, "Manual",
            [Row("c1", "11222333000181", 100m)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveManualBasketAsync(
            other.Id, saved.Analysis.Line.Id, input, null, "Não salvar",
            [Row("c2", "60701190000104", 110m)]));
        Assert.Single(await repository.GetReferencesAsync(saved.Analysis.Line.Id));
        Assert.Empty(await repository.GetLinesAsync(other.Id));
    }

    [Fact]
    public async Task ManualBasket_CrudPersistsCompositionAndReevaluatesAfterRestart()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Cestas manuais");
        var input = new QuotationLineInput("Café", 100m, "pacote", null, null);
        var analysis = await service.CaptureSampleAsync(project.Id, null, input, [
            Row("c1", "11222333000181", 98m),
            Row("c2", "60701190000104", 100m),
            Row("c3", "33000167000101", 102m)
        ]);

        var first = await service.SaveManualBasketAsync(
            project.Id,
            analysis.Line.Id,
            input,
            null,
            "Minha seleção",
            [Row("c1", "11222333000181", 98m), Row("c2", "60701190000104", 100m)]);
        var incomplete = first.Analysis.Baskets.Single(basket => basket.ManualBasketId == first.Basket.Id);
        Assert.Equal(QuotationBasketVisualState.ManualIncomplete, incomplete.VisualState);
        Assert.Equal(2, first.Basket.ReferenceIds.Count);

        var expanded = await service.SaveManualBasketAsync(
            project.Id,
            analysis.Line.Id,
            input,
            first.Basket.Id,
            "Minha seleção",
            [Row("c2", "60701190000104", 100m), Row("c3", "33000167000101", 102m)]);
        var convertedReferenceId = expanded.Basket.ReferenceIds[0];
        await service.SetManualBasketAggregationMethodAsync(
            expanded.Basket.Id,
            QuotationAggregationMethod.Median);
        await service.SetManualBasketConversionFactorAsync(
            expanded.Basket.Id,
            convertedReferenceId,
            1.5m);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.SetManualBasketConversionFactorAsync(
                expanded.Basket.Id,
                convertedReferenceId,
                0m));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SetManualBasketConversionFactorAsync(
                expanded.Basket.Id,
                convertedReferenceId,
                1.0000001m));
        var configured = Assert.IsType<QuotationLineAnalysis>(
            await service.GetAnalysisAsync(project.Id, analysis.Line.Id));
        await service.ConfirmBasketAsync(configured, expanded.Basket.Key);
        Assert.True(Assert.IsType<QuotationLineAnalysis>(
            await service.GetAnalysisAsync(project.Id, analysis.Line.Id)).Line.SelectionConfirmed);
        await service.SetManualBasketConversionFactorAsync(
            expanded.Basket.Id,
            convertedReferenceId,
            1.5m);
        var requiresConfirmation = Assert.IsType<QuotationLineAnalysis>(
            await service.GetAnalysisAsync(project.Id, analysis.Line.Id));
        Assert.False(requiresConfirmation.Line.SelectionConfirmed);
        await service.ConfirmBasketAsync(requiresConfirmation, expanded.Basket.Key);
        await service.UpdateWeightsAsync(analysis.Line.Id, new AdequacyWeights(40, 20, 10, 25, 5));

        var reopened = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath),
            new QuotationAnalyzer(Today));
        var restored = Assert.Single(await reopened.GetAnalysesAsync(project.Id));
        var manual = restored.Baskets.Single(basket => basket.ManualBasketId == first.Basket.Id);
        Assert.Equal(3, manual.References.Count);
        Assert.Equal(QuotationBasketVisualState.ManualInvalid, manual.VisualState);
        Assert.Contains("não entram no valor adotado", manual.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(QuotationAggregationMethod.Median, manual.AggregationMethod);
        Assert.Equal(1.5m, manual.PriceEntries.Single(entry =>
            entry.Reference.Id == convertedReferenceId).ConversionFactor);
        Assert.False(restored.Line.SelectionConfirmed);

        await reopened.RenameManualBasketAsync(first.Basket.Id, "Renomeada");
        Assert.Equal(
            "Renomeada",
            Assert.Single(await repository.GetManualBasketsAsync(analysis.Line.Id)).Name);
        await reopened.RemoveManualBasketReferenceAsync(first.Basket.Id, manual.References[0].Id);
        Assert.Equal(
            2,
            Assert.Single(await repository.GetManualBasketsAsync(analysis.Line.Id)).ReferenceIds.Count);
        await reopened.DeleteManualBasketAsync(first.Basket.Id);
        Assert.Empty(await repository.GetManualBasketsAsync(analysis.Line.Id));
    }

    [Fact]
    public async Task Backup_IncludesQuotationProjectsSnapshotsAndConfirmedChoice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var quotation = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await quotation.CreateProjectAsync("Projeto preservado");
        var analysis = await quotation.CaptureSampleAsync(
            project.Id,
            null,
            new QuotationLineInput("Café torrado", 100m, "pacote", null, null),
            [
                Row("c1", "11222333000181", 90m),
                Row("c2", "60701190000104", 100m),
                Row("c3", "33000167000101", 110m)
            ]);
        await quotation.ConfirmBasketAsync(analysis, analysis.Baskets.Single().Key);

        var backupPath = Path.Combine(database.Directory, "quotation-backup.pncpking");
        var backup = new BackupService(database.Repository);
        await backup.ExportAsync(backupPath);
        await quotation.CreateProjectAsync("Projeto posterior");
        await backup.ImportAsync(backupPath);

        var restored = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath),
            new QuotationAnalyzer(Today));
        var projects = await restored.GetProjectsAsync();
        var restoredAnalysis = Assert.Single(await restored.GetAnalysesAsync(Assert.Single(projects).Id));
        Assert.Equal("Projeto preservado", projects[0].Name);
        Assert.True(restoredAnalysis.Line.SelectionConfirmed);
        Assert.Equal(3, restoredAnalysis.References.Count);
        Assert.NotNull(restoredAnalysis.SelectedBasket);
    }

    [Fact]
    public async Task AutomationRun_PersistsImportedSearchesAndRecoversInterruptedItems()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Automática");
        var run = await service.CreateAutomationRunAsync(
            project.Id,
            Path.Combine(database.Directory, "saida.xlsx"),
            "Maria de Souza",
            SearchGeoFilter.Southeast,
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 7, 1),
            [
                new QuotationImportItem(1, "cafe -maquina \"pacote", "Café", 100m, "pacote", 30m, 45m, 2, 7),
                new QuotationImportItem(2, "acucar", "Açúcar", 50m, "kg", null, null, 1)
            ],
            AdequacyWeights.Default);

        var lines = await repository.GetLinesAsync(project.Id);
        Assert.Equal(2, lines.Count);
        Assert.Equal("cafe -maquina \"pacote", lines[0].SearchText);
        Assert.Equal(2, lines[0].RequestedBatchCount);
        Assert.Equal(7, lines[0].RequestedBasketSize);
        Assert.Equal(3, lines[1].RequestedBasketSize);
        Assert.Equal(QuotationAutomationItemState.Pending, lines[0].AutomationState);
        Assert.Equal(run.Id, lines[0].AutomationRunId);
        Assert.True(lines[0].DisplayOrder < lines[1].DisplayOrder);

        await service.UpdateAutomationItemStateAsync(
            lines[0].Id,
            QuotationAutomationItemState.Running,
            "executando");
        await service.UpdateAutomationRunStateAsync(
            run.Id,
            QuotationAutomationRunState.Running,
            "executando");
        await service.RecoverInterruptedAutomationAsync();

        lines = await repository.GetLinesAsync(project.Id);
        Assert.Equal(QuotationAutomationItemState.Pending, lines[0].AutomationState);
        var recovered = await service.GetLatestAutomationRunAsync(project.Id);
        Assert.NotNull(recovered);
        Assert.Equal(QuotationAutomationRunState.Pending, recovered.State);
        Assert.Equal(SearchGeoFilterKind.Southeast, recovered.GeoFilter.Kind);
        Assert.Equal("Maria de Souza", recovered.ResponsibleName);
    }

    [Fact]
    public async Task RenameAndCatalogSelection_DoNotChangeTechnicalSampleOrBasketState()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var project = await repository.CreateProjectAsync("Nomes");
        var lineId = Guid.NewGuid();
        await repository.SaveSampleAsync(
            project.Id,
            lineId,
            new QuotationLineInput("Café torrado técnico", 10m, "pacote", null, null),
            [
                Reference("rename-a", "c1", "11222333000181", 90m) with { LineId = lineId },
                Reference("rename-b", "c2", "60701190000104", 100m) with { LineId = lineId },
                Reference("rename-c", "c3", "33000167000101", 110m) with { LineId = lineId }
            ]);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var before = Assert.Single(await service.GetAnalysesAsync(project.Id));
        await repository.ConfirmBasketAsync(lineId, before.Baskets.Single().Key);
        var confirmed = Assert.Single(await repository.GetLinesAsync(project.Id));

        await repository.RenameLineDisplayNameAsync(lineId, "  Café   premium  ");
        await repository.SetLineCatalogSelectionAsync(lineId, new QuotationCatalogSelection
        {
            Kind = CatalogKind.Catmat,
            Code = "123456",
            Description = "CAFÉ TORRADO",
            SelectedAt = DateTimeOffset.UtcNow
        });

        var after = Assert.Single(await repository.GetLinesAsync(project.Id));
        Assert.Equal("Café premium", after.DisplayName);
        Assert.Equal(confirmed.Description, after.Description);
        Assert.Equal(confirmed.SampleVersion, after.SampleVersion);
        Assert.Equal(confirmed.SampledAt, after.SampledAt);
        Assert.Equal(confirmed.SearchText, after.SearchText);
        Assert.Equal(confirmed.SelectedBasketKey, after.SelectedBasketKey);
        Assert.Equal(confirmed.SelectionConfirmed, after.SelectionConfirmed);
        Assert.Equal("CATMAT 123456", after.CatalogSelection?.Label);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestedDetails_UpdatePreservesItemDataAndInvalidatesConfirmationOnlyWhenChanged(bool imported)
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var project = await repository.CreateProjectAsync("Dados opcionais");
        var lineId = Guid.NewGuid();
        if (imported)
        {
            var path = Path.Combine(database.Directory, "entrada.xlsx");
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.Worksheets.Add("Itens");
                sheet.Cell(1, 1).Value = "café";
                sheet.Cell(1, 2).Value = "Café torrado";
                sheet.Cell(1, 3).Value = 10;
                sheet.Cell(1, 4).Value = "pacote";
                sheet.Cell(1, 7).Value = 1;
                workbook.SaveAs(path);
            }
            var document = await new QuotationWorkbookImportService().ReadAsync(path);
            await repository.CreateAutomationRunAsync(project.Id, Path.Combine(database.Directory, "saida.xlsx"),
                "Responsável", SearchGeoFilter.All, Today.AddDays(-19), Today, document.Items, AdequacyWeights.Default);
            lineId = Assert.Single(await repository.GetLinesAsync(project.Id)).Id;
            await repository.UpdateAutomationItemStateAsync(lineId, QuotationAutomationItemState.Completed, "Concluído");
        }
        await repository.SaveSampleAsync(
            project.Id,
            lineId,
            new QuotationLineInput("Café torrado", 10m, "pacote", null, null),
            [
                Reference("details-a", "c1", "11222333000181", 90m) with { LineId = lineId },
                Reference("details-b", "c2", "60701190000104", 100m) with { LineId = lineId },
                Reference("details-c", "c3", "33000167000101", 110m) with { LineId = lineId }
            ]);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var before = Assert.Single(await service.GetAnalysesAsync(project.Id));
        await repository.ConfirmBasketAsync(lineId, before.Baskets.Single().Key);
        await repository.RenameLineDisplayNameAsync(lineId, "Café premium");
        await repository.SetLineCatalogSelectionAsync(lineId, new QuotationCatalogSelection
        {
            Kind = CatalogKind.Catmat,
            Code = "123456",
            Description = "CAFÉ TORRADO",
            SelectedAt = DateTimeOffset.UtcNow
        });
        var confirmed = Assert.Single(await repository.GetLinesAsync(project.Id));

        await service.UpdateLineRequestedDetailsAsync(lineId, 0m, "");

        var cleared = Assert.Single(await repository.GetLinesAsync(project.Id));
        Assert.Equal(0m, cleared.RequestedQuantity);
        Assert.Equal(string.Empty, cleared.RequestedUnit);
        Assert.False(cleared.SelectionConfirmed);
        Assert.Equal(confirmed.SelectedBasketKey, cleared.SelectedBasketKey);
        Assert.Equal(confirmed.SampleVersion, cleared.SampleVersion);
        Assert.Equal(confirmed.SearchText, cleared.SearchText);
        Assert.Equal(confirmed.PromptSet, cleared.PromptSet);
        Assert.Equal(confirmed.AutomationRunId, cleared.AutomationRunId);
        Assert.Equal(confirmed.AutomationState, cleared.AutomationState);
        Assert.Equal("Café premium", cleared.DisplayName);
        Assert.Equal("CATMAT 123456", cleared.CatalogSelection?.Label);
        Assert.Equal(3, (await repository.GetReferencesAsync(lineId)).Count);

        var clearedAnalysis = Assert.Single(await service.GetAnalysesAsync(project.Id));
        await repository.ConfirmBasketAsync(lineId, clearedAnalysis.Baskets.Single().Key);
        await service.UpdateLineRequestedDetailsAsync(lineId, 0m, "");
        Assert.True(Assert.Single(await repository.GetLinesAsync(project.Id)).SelectionConfirmed);

        await service.UpdateLineRequestedDetailsAsync(lineId, 25m, " caixa ");
        var completed = Assert.Single(await repository.GetLinesAsync(project.Id));
        Assert.Equal(25m, completed.RequestedQuantity);
        Assert.Equal("caixa", completed.RequestedUnit);
        Assert.False(completed.SelectionConfirmed);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.UpdateLineRequestedDetailsAsync(lineId, -1m, "caixa"));
        Assert.Equal(25m, Assert.Single(await repository.GetLinesAsync(project.Id)).RequestedQuantity);
        if (imported)
        {
            var reopened = new QuotationService(new SqliteQuotationRepository(database.Repository.DatabasePath), new QuotationAnalyzer(Today));
            await repository.ConfirmBasketAsync(lineId, completed.SelectedBasketKey!);
            var report = await reopened.GetReportAsync(project.Id);
            Assert.Equal(25m, Assert.Single(report.Lines).Line.RequestedQuantity);
            Assert.Equal("caixa", Assert.Single(report.Lines).Line.RequestedUnit);
            var path = Path.Combine(database.Directory, "editado.docx");
            await new QuotationWordService().ExportAsync(path, report, new());
            using var document = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(path, false);
            var table = Assert.Single(document.MainDocumentPart!.Document.Body!.Elements<DocumentFormat.OpenXml.Wordprocessing.Table>());
            var cells = table.Elements<DocumentFormat.OpenXml.Wordprocessing.TableRow>().Last()
                .Elements<DocumentFormat.OpenXml.Wordprocessing.TableCell>().Select(cell => cell.InnerText).ToArray();
            Assert.Contains("caixa", cells);
            Assert.Contains("25", cells);
        }
    }

    [Theory]
    [InlineData(125, 325, 3, true)]
    [InlineData(126, 326, 3, false)]
    [InlineData(75, 275, 3, true)]
    [InlineData(74, 274, 3, false)]
    [InlineData(0, 200, 3, false)]
    [InlineData(100, 100, 1, true)]
    public void PriceEvaluation_UsesBothInclusiveChecksAndTheExistingSinglePriceRule(
        int price, int total, int count, bool valid)
    {
        Assert.Equal(valid, QuotationMoney.EvaluatePrice(price, total, count, 2).IsValid);
    }

    [Fact]
    public void PriceEvaluation_UsesEffectiveConvertedPricesAndMedicationPrecision()
    {
        var normal = QuotationMoney.Truncate(1.2501m, 2);
        var medication = QuotationMoney.Truncate(1.2501m, 4);
        Assert.True(QuotationMoney.EvaluatePrice(normal, normal + 2m, 3, 2).IsValid);
        Assert.False(QuotationMoney.EvaluatePrice(medication, medication + 2m, 3, 4).IsValid);
        var converted = QuotationMoney.Truncate(10m * 10m, 2);
        Assert.True(QuotationMoney.EvaluatePrice(converted, 300m, 3, 2).IsValid);
        Assert.False(QuotationMoney.EvaluatePrice(10m, 210m, 3, 2).IsValid);
    }

    [Fact]
    public void PriceGroup_RequiresAtLeastThreeValidPrices()
    {
        Assert.Empty(QuotationMoney.EvaluatePriceGroup([], 2));
        Assert.Equal([false], QuotationMoney.EvaluatePriceGroup([100m], 2));
        Assert.Equal([false, false], QuotationMoney.EvaluatePriceGroup([100m, 100m], 2));
        Assert.Equal([true, true, true], QuotationMoney.EvaluatePriceGroup([125m, 100m, 100m], 2));
        Assert.Equal([true, true, true], QuotationMoney.EvaluatePriceGroup([75m, 100m, 100m], 2));
        Assert.Equal([false, false, false], QuotationMoney.EvaluatePriceGroup([126m, 100m, 100m], 2));
        Assert.Equal([false, false, false], QuotationMoney.EvaluatePriceGroup([74m, 100m, 100m], 2));
        Assert.Equal([true, true, true, false], QuotationMoney.EvaluatePriceGroup([100m, 100m, 100m, 150m], 2));
        Assert.Equal([false, false, false], QuotationMoney.EvaluatePriceGroup([100m, 100m, 0m], 2));
    }

    [Fact]
    public void PriceGroup_UsesQuotationPrecisionAndEffectivePrices()
    {
        Assert.Equal([true, true, true], QuotationMoney.EvaluatePriceGroup([1.2501m, 1m, 1m], 2));
        Assert.Equal([false, false, false], QuotationMoney.EvaluatePriceGroup([1.2501m, 1m, 1m], 4));
        Assert.Equal([true, true, true], QuotationMoney.EvaluatePriceGroup([10m * 10m, 100m, 100m], 2));
    }

    [Fact]
    public async Task Workbook_UsesDisplayNameAndCatalogCodeInItemTitle()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var line = Line("Descrição técnica", 1m, "unidade") with
        {
            DisplayName = "Nome amigável",
            CatalogSelection = new QuotationCatalogSelection
            {
                Kind = CatalogKind.Catser,
                Code = "9876",
                Description = "SERVIÇO",
                SelectedAt = DateTimeOffset.UtcNow
            }
        };
        var analysis = analyzer.Analyze(line, []);
        var path = Path.Combine(Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "catalog-title.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(
                    new QuotationProject(Guid.NewGuid(), "Catálogo", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                    [analysis]),
                "Maria de Souza");
            using var workbook = new XLWorkbook(path);
            Assert.Equal("Item 1 - Nome amigável (CATSER 9876)", workbook.Worksheet(1).Cell("B4").GetString());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Workbook_PreservesTemplateAndBuildsConsecutiveDynamicBlocks()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(Guid.NewGuid(), "Cotação teste", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var resolvedLine = Line("Café torrado", 100m, "pacote");
        var resolved = analyzer.Analyze(resolvedLine, [
            Reference("a", "c1", "11222333000181", 90m) with
            {
                SupplierMunicipality = "Ribeirão Preto",
                SupplierUf = "SP"
            },
            Reference("b", "c2", "60701190000104", 100m),
            Reference("c", "c3", "33000167000101", 110m)
        ]);
        resolved = resolved with
        {
            Line = resolved.Line with
            {
                SelectedBasketKey = resolved.Baskets.Single().Key,
                SelectionConfirmed = true
            }
        };
        var pending = analyzer.Analyze(Line("Açúcar", 10m, "pacote"), []);
        var path = Path.Combine(Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "quote.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [resolved, pending]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            Assert.Equal(2, workbook.Worksheets.Count);
            var sheet = workbook.Worksheet(1);
            Assert.Equal(" Análise 1 a 5", sheet.Name);
            Assert.Equal("PLANILHA DE AVALIAÇÃO DE PREÇOS", sheet.Cell("B2").GetString());
            var picture = Assert.Single(sheet.Pictures);
            Assert.Equal(2, picture.TopLeftCell.Address.ColumnNumber);
            Assert.Equal(2, picture.TopLeftCell.Address.RowNumber);
            Assert.True(picture.Width <= Math.Floor((sheet.Column(2).Width * 7d) + 5d));
            Assert.True(picture.Height <= sheet.Row(2).Height * 96d / 72d);
            Assert.InRange(
                Math.Abs(
                    picture.Width / (double)picture.Height -
                    picture.OriginalWidth / (double)picture.OriginalHeight),
                0,
                0.01);
            Assert.True(sheet.Cell("B2").IsMerged());
            Assert.True(sheet.Cell("J2").IsMerged());
            Assert.Equal(180d, sheet.Row(2).Height);
            Assert.True(sheet.Column(7).IsHidden);
            Assert.True(sheet.Column(8).IsHidden);
            Assert.True(sheet.Column(11).IsHidden);
            Assert.False(sheet.ShowGridLines);

            Assert.Equal("Item 1 - Café torrado", sheet.Cell("B4").GetString());
            Assert.True(sheet.Cell("B4").IsMerged());
            Assert.Equal("EMPRESA", sheet.Cell("B5").GetString());
            Assert.Equal("CNPJ", sheet.Cell("C5").GetString());
            Assert.Equal(
                "FONTE DE PESQUISA                                                  IN SEGES Nº 65, ART. 5º",
                sheet.Cell("D5").GetString());
            Assert.Equal("DATA HOMOLOGAÇÃO/OBTENÇÃO DOS PREÇOS", sheet.Cell("E5").GetString());
            Assert.Equal("VALOR DA COTAÇÃO", sheet.Cell("F5").GetString());
            Assert.Equal(
                "Fornecedor a (Ribeirão Preto/SP)",
                sheet.Cell("B6").GetString());
            Assert.True(sheet.Row(5).Height >= 64.5d);
            Assert.True(sheet.Row(12).Height >= 64.5d);
            Assert.True(sheet.Cell("F5").Style.Alignment.WrapText);
            Assert.True(sheet.Cell("I12").Style.Alignment.WrapText);
            Assert.Equal(
                "UTILIZAÇÃO DO MÉTODO DE IDENTIFICAÇÃO DE PREÇO EXCESSIVO",
                sheet.Cell("I12").GetString());
            Assert.Equal(
                "UTILIZAÇÃO DO MÉTODO DE IDENTIFICAÇÃO DE PREÇO INEXEQUÍVEL",
                sheet.Cell("J12").GetString());
            Assert.All(sheet.Range("D6:D8").Cells(), cell =>
                Assert.Equal("Inciso II", cell.GetString()));
            Assert.Equal(90m, sheet.Cell("F6").GetValue<decimal>());
            Assert.Equal(
                "IF(F6=\"\",\"\",IFERROR(TRUNC(AVERAGE(F7:F8),2),\"\"))",
                sheet.Cell("G6").FormulaA1);
            Assert.Equal(
                "IF(OR(F6=\"\",G6=\"\",G6=0),\"\",F6/G6-1)",
                sheet.Cell("H6").FormulaA1);
            Assert.Equal(
                "IF(OR(F6=\"\",F6<=0),\"\",IF(OR(I6=\"EXCESSIVO\",J6=\"INEXEQUÍVEL\"),\"\",F6))",
                sheet.Cell("K6").FormulaA1);
            Assert.Equal(
                "IFERROR(TRUNC(SUM(K6:K8)/COUNTIF(K6:K8,\">0\"),2),\"\")",
                sheet.Cell("C9").FormulaA1);
            Assert.True(sheet.Cell("C9").IsMerged());
            Assert.True(sheet.Cell("F9").IsMerged());

            Assert.All(sheet.Range("A10:K10").Cells(), cell => Assert.True(cell.IsEmpty()));
            Assert.DoesNotContain(sheet.MergedRanges, range =>
                range.RangeAddress.FirstAddress.RowNumber == 10);
            Assert.Equal("Item 2 - Açúcar", sheet.Cell("B11").GetString());
            Assert.Equal("Preço 1 não obtido", sheet.Cell("B13").GetString());
            Assert.Equal("Preço 2 não obtido", sheet.Cell("B14").GetString());
            Assert.Equal("Preço 3 não obtido", sheet.Cell("B15").GetString());
            Assert.True(sheet.Cell("F13").IsEmpty());
            Assert.Equal(
                "IF(F13=\"\",\"\",IFERROR(TRUNC(AVERAGE(F14:F15),2),\"\"))",
                sheet.Cell("G13").FormulaA1);
            Assert.Equal(
                "IFERROR(TRUNC(SUM(K13:K15)/COUNTIF(K13:K15,\">0\"),2),\"\")",
                sheet.Cell("C16").FormulaA1);
            Assert.True(sheet.Cell("C16").IsMerged());
            Assert.All(sheet.Range("A17:K17").Cells(), cell => Assert.True(cell.IsEmpty()));
            Assert.Equal("Responsável pela cotação:", sheet.Cell("B18").GetString());
            Assert.Equal(
                "Maria de Souza\nAgente de Administração",
                sheet.Cell("C18").GetString());
            Assert.True(sheet.Cell("C18").IsMerged());
            Assert.True(sheet.Cell("I18").IsMerged());
            Assert.Equal(
                XLAlignmentHorizontalValues.Center,
                sheet.Cell("C18").Style.Alignment.Horizontal);
            Assert.Equal(
                XLAlignmentVerticalValues.Center,
                sheet.Cell("C18").Style.Alignment.Vertical);
            Assert.True(sheet.Cell("C18").Style.Alignment.WrapText);
            Assert.True(sheet.Cell("B25").IsEmpty());
            Assert.Equal(
                18,
                sheet.LastCellUsed(XLCellsUsedOptions.Contents)!.Address.RowNumber);
            Assert.Equal(6, sheet.ConditionalFormats.Count());
            Assert.Equal(XLCalculateMode.Auto, workbook.CalculateMode);
            Assert.True(workbook.CalculationOnSave);
            Assert.True(workbook.ForceFullCalculation);
            Assert.True(workbook.FullCalculationOnLoad);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Workbook_RejectsAnEmptyResponsibleNameBeforeCreatingTheFile()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "PNCPKing.Tests",
            Guid.NewGuid().ToString("N"),
            "invalid-responsible.xlsx");
        var report = new QuotationProjectReport(
            new QuotationProject(
                Guid.NewGuid(),
                "Responsável obrigatório",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow),
            []);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            new QuotationWorkbookService().ExportAsync(path, report, "   "));

        Assert.Equal("responsibleName", exception.ParamName);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Workbook_UsesBuyerLocationAndExpandsLongSupplierRows()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(
            Guid.NewGuid(),
            "Localidade do órgão comprador",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        var line = Line("Café torrado", 100m, "pacote");
        var longSupplierName = string.Join(
            " ",
            Enumerable.Repeat("EMPRESA FORNECEDORA COM RAZÃO SOCIAL EXTENSA", 8));
        var analysis = analyzer.Analyze(line, [
            Reference("complete", "c1", "11222333000181", 90m) with
            {
                SupplierName = longSupplierName,
                SupplierMunicipality = "Ribeirão Preto",
                SupplierUf = "sp",
                Municipality = "Patrocínio Paulista",
                Uf = "SP"
            },
            Reference("missing", "c2", "60701190000104", 100m) with
            {
                SupplierMunicipality = "Sertãozinho",
                SupplierUf = "SP",
                Municipality = "Uberaba",
                Uf = "MG"
            },
            Reference("invalid", "c3", "33000167000101", 110m) with
            {
                SupplierMunicipality = "Franca",
                SupplierUf = "SP",
                Municipality = string.Empty,
                Uf = "XX"
            }
        ]);
        analysis = Confirm(analysis, analysis.Baskets.Single(basket => basket.IsRecommended));
        var path = Path.Combine(
            Path.GetTempPath(),
            "PNCPKing.Tests",
            Guid.NewGuid().ToString("N"),
            "supplier-location.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [analysis]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            Assert.Equal(2, workbook.Worksheets.Count);
            var sheet = workbook.Worksheet(1);
            var expectedComplete = $"{longSupplierName} (Patrocínio Paulista/SP)";
            const string expectedOtherState = "Fornecedor missing (Uberaba/MG)";
            var supplierCells = sheet.Range("B6:B8").Cells().ToArray();
            Assert.Contains(supplierCells, cell => cell.GetString() == expectedComplete);
            Assert.Contains(supplierCells, cell => cell.GetString() == expectedOtherState);
            Assert.Contains(supplierCells, cell => cell.GetString() == "Fornecedor invalid");
            var longSupplierCell = supplierCells.Single(cell => cell.GetString() == expectedComplete);
            Assert.True(longSupplierCell.Style.Alignment.WrapText);
            Assert.True(sheet.Row(longSupplierCell.Address.RowNumber).Height > 12.75d);
            Assert.All(supplierCells, cell =>
                Assert.DoesNotContain("{{", cell.GetString(), StringComparison.Ordinal));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Workbook_WritesPriceDatesAndPreservesSourceLinksInReferences()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(
            Guid.NewGuid(), "CNPJ e URL", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var longUrl = "https://pncp.gov.br/app/editais/teste/2026/1?documento=" +
                      new string('a', 280);
        var analysis = analyzer.Analyze(
            Line("Café", 10m, "pacote"),
            [
                Reference("numeric", "c1", "03370573000103", 40m) with { PortalUrl = longUrl },
                Reference("alpha", "c2", "12ABC34501DE35", 41m),
                Reference("other", "c3", "NI-123", 42m)
            ]);
        analysis = Confirm(analysis, analysis.Baskets.Single(basket => basket.IsRecommended));
        var path = Path.Combine(
            Path.GetTempPath(),
            "PNCPKing.Tests",
            Guid.NewGuid().ToString("N"),
            "cnpj-url.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [analysis]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            Assert.Equal(2, workbook.Worksheets.Count);
            var sheet = workbook.Worksheet(1);
            var taxIds = sheet.Range("C6:C8").Cells().Select(cell => cell.GetString()).ToArray();
            Assert.Contains("03.370.573/0001-03", taxIds);
            Assert.Contains("12.ABC.345/01DE-35", taxIds);
            Assert.Contains("NI123", taxIds);
            Assert.All(sheet.Range("C6:C8").Cells(), cell => Assert.Equal(XLDataType.Text, cell.DataType));
            Assert.Equal("Inciso II", sheet.Cell("D6").GetString());
            Assert.Equal("DATA HOMOLOGAÇÃO/OBTENÇÃO DOS PREÇOS", sheet.Cell("E5").GetString());
            Assert.Equal(Today.AddDays(-20).ToDateTime(TimeOnly.MinValue), sheet.Cell("E6").GetDateTime());
            Assert.Equal(XLDataType.DateTime, sheet.Cell("E6").DataType);
            Assert.Equal("dd/MM/yyyy", sheet.Cell("E6").Style.NumberFormat.Format);
            Assert.Contains(workbook.Worksheet("Referências").Column(26).CellsUsed(), cell => cell.GetString() == longUrl);
            Assert.False(sheet.Hyperlinks.TryGet(sheet.Cell("E6").Address, out _));
            Assert.InRange(sheet.Column(5).Width, 26.0, 28.0);
            Assert.Contains("0.00", sheet.Cell("F6").Style.NumberFormat.Format, StringComparison.Ordinal);
            Assert.DoesNotContain("0.0000", sheet.Cell("F6").Style.NumberFormat.Format, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Garrafao_PreservesOldHomologationSeparatelyFromRecentPublication()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(new DateOnly(2026, 10, 7)));
        var project = await service.CreateProjectAsync("Garrafões Térmicos");
        var publication = new DateTimeOffset(2026, 1, 16, 9, 29, 4, TimeSpan.FromHours(-3));
        var homologation = new DateOnly(2025, 10, 7);
        var row = Row("08142655000106-1-000157/2025", "08236940000196", 54.99m);
        row = row with
        {
            Contract = row.Contract with { PublicationDate = publication },
            Item = row.Item with { ItemNumber = 58, Description = "Garrafão térmico 5 litros" },
            Result = row.Result! with { ItemNumber = 58, ResultDate = homologation }
        };
        var captured = await service.SaveManualBasketAsync(
            project.Id, null, new("Garrafão térmico 5 litros", 126m, "unidade", null, null),
            null, "Garrafão", [row]);
        await service.ConfirmBasketAsync(captured.Analysis, captured.Basket.Key);
        Assert.Equal(0m, Assert.Single(captured.Analysis.Baskets).MaximumDeviationPercent);
        var reference = Assert.Single(await repository.GetReferencesAsync(captured.Analysis.Line.Id));
        var display = new QuotationPriceDisplayRow(reference, false);
        Assert.Equal(homologation, display.ResultDate);
        Assert.Equal(publication, display.PublicationDate);
        Assert.Equal(54.99m, display.UnitPrice);
        Assert.Null(new QuotationPriceDisplayRow(reference with { ResultDate = null }, false).ResultDate);

        var reopened = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath),
            new QuotationAnalyzer(new DateOnly(2026, 10, 7)));
        var path = Path.Combine(database.Directory, "garrafoes.xlsx");
        await new QuotationWorkbookService().ExportAsync(
            path, await reopened.GetReportAsync(project.Id), "Responsável");
        using var workbook = new XLWorkbook(path);
        Assert.Equal(homologation.ToDateTime(TimeOnly.MinValue),
            workbook.Worksheet(1).Cell("E6").GetDateTime());
        Assert.Equal(homologation.ToDateTime(TimeOnly.MinValue),
            workbook.Worksheet("Referências").Cell("L2").GetDateTime());
    }

    [Fact]
    public async Task Workbook_ExportsEachResultDateAndDoesNotInventMissingDates()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(Guid.NewGuid(), "Datas", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var analysis = analyzer.Analyze(Line("Café", 10m, "pacote"),
        [
            Reference("missing", "c1", "03370573000103", 40m) with { ResultDate = null },
            Reference("first", "c2", "60701190000104", 41m) with { ResultDate = Today.AddDays(-5) },
            Reference("second", "c3", "11222333000181", 42m) with { ResultDate = Today.AddDays(-1) }
        ]);
        analysis = Confirm(analysis, analysis.Baskets.Single(basket => basket.IsRecommended));
        await using var database = await TestDatabase.CreateAsync();
        var path = Path.Combine(database.Directory, "dates.xlsx");
        await new QuotationWorkbookService().ExportAsync(path, new QuotationProjectReport(project, [analysis]), "Responsável");
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Assert.Equal("Não informada", sheet.Cell("E6").GetString());
        Assert.Equal(Today.AddDays(-5).ToDateTime(TimeOnly.MinValue), sheet.Cell("E7").GetDateTime());
        Assert.Equal(Today.AddDays(-1).ToDateTime(TimeOnly.MinValue), sheet.Cell("E8").GetDateTime());
    }

    [Fact]
    public async Task Workbook_CompletesAShortBasketToThreePriceRows()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(Guid.NewGuid(), "Cotação curta", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var analysis = analyzer.Analyze(Line("Café", 10m, "pacote"), [
            Reference("melhor", "c1", "11222333000181", 40m),
            Reference("segunda", "c2", "60701190000104", 42m)
        ]);
        var path = Path.Combine(Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "short.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [analysis]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            Assert.Equal(2, workbook.Worksheets.Count);
            var sheet = workbook.Worksheet(1);
            Assert.Equal("Item 1 - Café", sheet.Cell("B4").GetString());
            Assert.Equal(
                "Fornecedor melhor (Ribeirão Preto/SP)",
                sheet.Cell("B6").GetString());
            Assert.Equal(
                "Fornecedor segunda (Ribeirão Preto/SP)",
                sheet.Cell("B7").GetString());
            Assert.Equal("Preço 3 não obtido", sheet.Cell("B8").GetString());
            Assert.True(sheet.Cell("C8").IsEmpty());
            Assert.True(sheet.Cell("D8").IsEmpty());
            Assert.True(sheet.Cell("E8").IsEmpty());
            Assert.True(sheet.Cell("F8").IsEmpty());
            Assert.True(sheet.Cell("B8").Style.Font.Italic);
            Assert.Equal(XLColor.DarkRed, sheet.Cell("B8").Style.Font.FontColor);
            Assert.Equal(
                "IF(F8=\"\",\"\",IFERROR(TRUNC(AVERAGE(F6:F7),2),\"\"))",
                sheet.Cell("G8").FormulaA1);
            Assert.Equal(
                "IFERROR(TRUNC(SUM(K6:K8)/COUNTIF(K6:K8,\">0\"),2),\"\")",
                sheet.Cell("C9").FormulaA1);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Workbook_ExpandsAManualBasketBeyondSeventeenPrices()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(
            Guid.NewGuid(), "Cesta manual extensa", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var line = Line("Item com vinte preços", 10m, "pacote");
        var references = Enumerable.Range(1, 20)
            .Select(number => Reference(
                $"manual-{number:D2}",
                $"contract-{number:D2}",
                "11222333000181",
                80m + number))
            .ToArray();
        var analysis = analyzer.Analyze(
            line,
            references,
            [Manual(line, "Manual extensa", references.Select(reference => reference.Id).ToArray())]);
        analysis = Confirm(analysis, analysis.Baskets.Single(basket => basket.IsManual));

        var path = Path.Combine(
            Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "manual.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [analysis]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            Assert.Equal(2, workbook.Worksheets.Count);
            var sheet = workbook.Worksheet(1);
            Assert.Equal("Item 1 - Item com vinte preços", sheet.Cell("B4").GetString());
            Assert.All(sheet.Range("D6:D25").Cells(), cell =>
                Assert.Equal("Inciso II", cell.GetString()));
            Assert.Equal(81m, sheet.Cell("F6").GetValue<decimal>());
            Assert.Equal(100m, sheet.Cell("F25").GetValue<decimal>());
            Assert.Equal(
                "IF(F6=\"\",\"\",IFERROR(TRUNC(AVERAGE(F7:F25),2),\"\"))",
                sheet.Cell("G6").FormulaA1);
            Assert.Equal(
                "IF(F25=\"\",\"\",IFERROR(TRUNC(AVERAGE(F6:F24),2),\"\"))",
                sheet.Cell("G25").FormulaA1);
            Assert.Equal(
                "IFERROR(TRUNC(SUM(K6:K25)/COUNTIF(K6:K25,\">0\"),2),\"\")",
                sheet.Cell("C26").FormulaA1);
            Assert.True(sheet.Cell("C26").IsMerged());
            Assert.NotEqual("Responsável pela cotação:", sheet.Cell("B25").GetString());
            Assert.All(sheet.Range("A27:K27").Cells(), cell => Assert.True(cell.IsEmpty()));
            Assert.Equal("Responsável pela cotação:", sheet.Cell("B28").GetString());
            Assert.Equal(
                "Maria de Souza\nAgente de Administração",
                sheet.Cell("C28").GetString());
            Assert.True(sheet.Cell("C28").IsMerged());
            Assert.True(sheet.Cell("I28").IsMerged());
            Assert.Equal(
                28,
                sheet.LastCellUsed(XLCellsUsedOptions.Contents)!.Address.RowNumber);
            Assert.Equal(3, sheet.ConditionalFormats.Count());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Workbook_UsesConvertedManualPricesAndMedianOfValidPrices()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(
            Guid.NewGuid(), "Conversão", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var line = Line("Café", 10m, "pacote") with { MaximumUnitPrice = 15m };
        var references = new[]
        {
            Reference("a", "ca", "11222333000181", 10.999m),
            Reference("b", "cb", "60701190000104", 10.02m),
            Reference("c", "cc", "33000167000101", 20.01m)
        };
        var manual = Manual(line, "Convertida", "a", "b", "c") with
        {
            AggregationMethod = QuotationAggregationMethod.Median,
            ConversionFactors = new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["a"] = 1.5m,
                ["b"] = 1m,
                ["c"] = 0.5m
            }
        };
        var analysis = analyzer.Analyze(line, references, [manual]);
        analysis = Confirm(analysis, analysis.Baskets.Single(value => value.IsManual));
        var path = Path.Combine(
            Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "converted.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [analysis]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            Assert.Equal(2, workbook.Worksheets.Count);
            var sheet = workbook.Worksheet(1);
            Assert.All(sheet.Range("D6:D8").Cells(), cell =>
                Assert.Equal("Inciso II", cell.GetString()));
            Assert.Equal([10m, 10.02m, 16.49m],
                sheet.Range("F6:F8").Cells().Select(cell => cell.GetValue<decimal>()).ToArray());
            Assert.Equal("EXCESSIVO", sheet.Cell("I8").GetString());
            Assert.Equal(string.Empty, sheet.Cell("K8").GetString());
            Assert.Equal(10.01m, sheet.Cell("C9").GetValue<decimal>());
            Assert.Equal(analysis.SelectedBasket!.AdoptedPrice, sheet.Cell("C9").GetValue<decimal>());
            Assert.Equal("Mediana dos preços válidos", sheet.Cell("B9").GetString());
            Assert.Equal(
                "IF(COUNTIF(K6:K8,\">0\")=0,\"\",TRUNC(MEDIAN(K6:K8),2))",
                sheet.Cell("C9").FormulaA1);

            var referencesSheet = workbook.Worksheet("Referências");
            Assert.Equal([10m, 10.02m, 16.49m],
                referencesSheet.Range("G2:G4").Cells()
                    .Select(cell => cell.GetValue<decimal>()).ToArray());
            Assert.DoesNotContain(referencesSheet.CellsUsed(), cell =>
                cell.GetString().Contains("1.5", StringComparison.Ordinal));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false, false, QuotationAggregationMethod.Mean)]
    [InlineData(true, false, QuotationAggregationMethod.Mean)]
    [InlineData(false, false, QuotationAggregationMethod.Median)]
    [InlineData(true, false, QuotationAggregationMethod.Median)]
    [InlineData(false, true, QuotationAggregationMethod.Mean)]
    [InlineData(true, true, QuotationAggregationMethod.Mean)]
    [InlineData(false, true, QuotationAggregationMethod.Median)]
    [InlineData(true, true, QuotationAggregationMethod.Median)]
    public async Task Workbook_CentroCulturalAggregatesOnlyPricesValidInBothChecks(
        bool manual, bool medication, QuotationAggregationMethod method)
    {
        var project = new QuotationProject(
            Guid.NewGuid(), "Centro Cultural Evento", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            IsMedication = medication
        };
        var line = Line("Locação Microfone com Fio", 1m, "unidade");
        decimal[] prices = [38m, 42m, 88.44m, 89.11m, 100m, 133m, 185m];
        var divisor = medication ? 100m : 1m;
        var references = prices.Select((price, index) => Reference(
            $"price-{index}", $"contract-{index}", "11222333000181", price / divisor)).ToArray();
        var manualBasket = Manual(line, "Microfones", references.Select(value => value.Id).ToArray()) with
        {
            AggregationMethod = method
        };
        var analysis = new QuotationAnalyzer(Today).Analyze(
            line, references, [manualBasket], project.PriceDecimalPlaces);
        var basket = analysis.Baskets.Single(value => value.IsManual) with
        {
            Kind = manual ? QuotationBasketKind.Manual : QuotationBasketKind.Automatic
        };
        analysis = Confirm(analysis with { Baskets = [basket] }, basket);
        var path = Path.Combine(
            Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "centro-cultural.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path, new QuotationProjectReport(project, [analysis]), "Responsável");
            using var workbook = new XLWorkbook(path);
            var sheet = workbook.Worksheet(1);
            Assert.Equal(prices.Select(price => price / divisor),
                sheet.Range("F6:F12").Cells().Select(cell => cell.GetValue<decimal>()));
            Assert.All(sheet.Range("J6:J7").Cells(), cell => Assert.Equal("INEXEQUÍVEL", cell.GetString()));
            Assert.All(sheet.Range("I11:I12").Cells(), cell => Assert.Equal("EXCESSIVO", cell.GetString()));
            Assert.All(sheet.Range("I8:J10").Cells(), cell => Assert.Equal("VÁLIDO", cell.GetString()));
            Assert.Equal(new[] { 88.44m / divisor, 89.11m / divisor, 100m / divisor },
                sheet.Range("K8:K10").Cells().Select(cell => cell.GetValue<decimal>()).ToArray());
            foreach (var address in new[] { "K6", "K7", "K11", "K12" })
                Assert.Equal(string.Empty, sheet.Cell(address).GetString());
            var expected = (method == QuotationAggregationMethod.Mean ? 92.51m : 89.11m) / divisor;
            Assert.Equal(expected, sheet.Cell("C13").GetValue<decimal>());
            Assert.Equal(expected, basket.AdoptedPrice);
            Assert.Equal(expected, new QuotationLineDisplay(analysis).SelectedAveragePrice);
            Assert.All(workbook.Worksheet("Referências").Range("W2:W8").Cells(),
                cell => Assert.Equal(expected, cell.GetValue<decimal>()));
        }
        finally
        {
            if (Directory.Exists(Path.GetDirectoryName(path)))
                Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public async Task Workbook_LeavesMissingRequestedQuantityAndUnitBlank()
    {
        var analyzer = new QuotationAnalyzer(Today);
        var project = new QuotationProject(
            Guid.NewGuid(),
            "Campos opcionais",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        var analysis = analyzer.Analyze(
            Line("Café torrado", 0m, ""),
            [
                Reference("blank-a", "c1", "11222333000181", 90m),
                Reference("blank-b", "c2", "60701190000104", 100m),
                Reference("blank-c", "c3", "33000167000101", 110m)
            ]);
        analysis = Confirm(analysis, analysis.Baskets.Single());
        var path = Path.Combine(
            Path.GetTempPath(), "PNCPKing.Tests", Guid.NewGuid().ToString("N"), "blank-fields.xlsx");
        try
        {
            await new QuotationWorkbookService().ExportAsync(
                path,
                new QuotationProjectReport(project, [analysis]),
                "Maria de Souza");

            using var workbook = new XLWorkbook(path);
            var references = workbook.Worksheet("Referências");
            Assert.All(references.Range("C2:C4").Cells(), cell => Assert.True(cell.IsEmpty()));
            Assert.All(references.Range("D2:D4").Cells(), cell => Assert.True(cell.IsEmpty()));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false, false, QuotationAggregationMethod.Mean)]
    [InlineData(false, true, QuotationAggregationMethod.Mean)]
    [InlineData(true, false, QuotationAggregationMethod.Mean)]
    [InlineData(true, true, QuotationAggregationMethod.Mean)]
    [InlineData(true, false, QuotationAggregationMethod.Median)]
    [InlineData(true, true, QuotationAggregationMethod.Median)]
    public async Task BasketWithoutValidPrices_HasNoAdoptedValueInTheAppOrExcel(
        bool manual, bool medication, QuotationAggregationMethod method)
    {
        await using var database = await TestDatabase.CreateAsync();
        var project = new QuotationProject(
            Guid.NewGuid(), "Sem preços válidos", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            IsMedication = medication
        };
        var line = Line("Café", 1m, "pacote");
        decimal[] prices = [10m, 100m, 1000m];
        var references = prices.Select((price, index) => Reference(
            $"r{index}", $"c{index}", "11222333000181", price)).ToArray();
        var manualBasket = Manual(line, "Sem válidos", references.Select(value => value.Id).ToArray()) with
        {
            AggregationMethod = method
        };
        var analysis = new QuotationAnalyzer(Today).Analyze(
            line, references, manual ? [manualBasket] : [], project.PriceDecimalPlaces);
        var basket = Assert.Single(analysis.Baskets, value => value.IsManual == manual);
        analysis = Confirm(analysis, basket);
        Assert.Equal(0m, basket.AdoptedPrice);
        Assert.Null(new QuotationLineDisplay(analysis).SelectedAveragePrice);
        Assert.Equal("Sem preços válidos", new QuotationBasketDisplay(basket).AdoptedPriceText);
        Assert.Equal("Sem preços válidos", new QuotationLineDisplay(analysis).Status);
        Assert.False(basket.IsCheapest);
        Assert.False(basket.IsMostExpensive);

        var path = Path.Combine(database.Directory, "sem-validos.xlsx");
        var report = new QuotationProjectReport(project, [analysis]);
        await new QuotationWorkbookService().ExportAsync(path, report, "Responsável");
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Assert.All(sheet.Range("K6:K8").Cells(), cell => Assert.Equal(string.Empty, cell.GetString()));
        Assert.Equal(string.Empty, sheet.Cell("C9").GetString());
        Assert.All(workbook.Worksheet("Referências").Range("W2:W4").Cells(), cell => Assert.True(cell.IsEmpty()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new QuotationWordService()
            .ExportPriceTableAsync(Path.Combine(database.Directory, "sem-validos.docx"), report));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PricesTruncatedToZero_DoNotBecomeAnAdoptedValueOrAnExcelDivisionError(bool medication)
    {
        await using var database = await TestDatabase.CreateAsync();
        var project = new QuotationProject(
            Guid.NewGuid(), "Precisão", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            IsMedication = medication
        };
        var line = Line("Café", 1m, "pacote");
        var references = Enumerable.Range(1, 3).Select(index =>
            Reference($"r{index}", $"c{index}", "11222333000181", 0.0001m)).ToArray();
        var manual = Manual(line, "Conversão", references.Select(value => value.Id).ToArray()) with
        {
            ConversionFactors = references.ToDictionary(value => value.Id, _ => 0.1m),
            AggregationMethod = QuotationAggregationMethod.Median
        };
        var analysis = new QuotationAnalyzer(Today).Analyze(line, references, [manual], project.PriceDecimalPlaces);
        var basket = Assert.Single(analysis.Baskets, value => value.IsManual);
        analysis = Confirm(analysis, basket);
        Assert.Null(new QuotationLineDisplay(analysis).SelectedAveragePrice);
        var path = Path.Combine(database.Directory, "zero.xlsx");
        await new QuotationWorkbookService().ExportAsync(
            path, new QuotationProjectReport(project, [analysis]), "Responsável");
        using var workbook = new XLWorkbook(path);
        Assert.All(workbook.Worksheet(1).Range("H6:K8").Cells(),
            cell => Assert.Equal(string.Empty, cell.GetString()));
        Assert.Equal(string.Empty, workbook.Worksheet(1).Cell("C9").GetString());
    }

    [Fact]
    public async Task SavedHydrometerBasket_ReopensWithTheSameAdoptedValueAsExcel()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath), new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Hidrômetros");
        var analysis = await service.CaptureSampleAsync(project.Id, null,
            new("Café", 1m, "pacote", null, null), [
                Row("c1", "11222333000181", 64.90m),
                Row("c2", "60701190000104", 65m),
                Row("c3", "33000167000101", 83.90m)
            ]);
        await service.ConfirmBasketAsync(analysis, Assert.Single(analysis.Baskets).Key);
        var reopened = new QuotationService(
            new SqliteQuotationRepository(database.Repository.DatabasePath), new QuotationAnalyzer(Today));
        var report = await reopened.GetReportAsync(project.Id);
        var selected = Assert.Single(report.Lines).SelectedBasket!;
        Assert.Equal(64.95m, selected.AdoptedPrice);
        Assert.Equal(3, selected.References.Count);
        var path = Path.Combine(database.Directory, "reaberta.xlsx");
        await new QuotationWorkbookService().ExportAsync(path, report, "Responsável");
        using var workbook = new XLWorkbook(path);
        Assert.Equal(selected.AdoptedPrice, workbook.Worksheet(1).Cell("C9").GetValue<decimal>());
    }

    [Theory]
    [InlineData("0.1234", "1", "0.1234")]
    [InlineData("0.0001", "1", "0.0001")]
    [InlineData("0.1234", "1.234567", "0.1523")]
    [InlineData("10.9999", "1.5", "16.4998")]
    public void MedicationBasket_PreservesFourPlacesAfterConversion(string priceText, string factorText, string expectedText)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var price = decimal.Parse(priceText, culture);
        var factor = decimal.Parse(factorText, culture);
        var expected = decimal.Parse(expectedText, culture);
        var line = Line("Medicamento", 100m, "unidade");
        var reference = Reference("a", "ca", "11222333000181", price);
        var manual = Manual(line, "Convertida", "a") with
        {
            ConversionFactors = new Dictionary<string, decimal> { ["a"] = factor }
        };
        var analysis = new QuotationAnalyzer(Today).Analyze(line, [reference], [manual], priceDecimalPlaces: 4);
        var basket = Assert.Single(analysis.Baskets);
        Assert.Equal(4, analysis.PriceDecimalPlaces);
        Assert.Equal(expected, Assert.Single(basket.PriceEntries).EffectiveUnitPrice);
        Assert.Equal(expected, basket.AdoptedPrice);
        Assert.Equal(price, reference.UnitPrice);

        var displayed = new PNCPKing.App.ViewModels.QuotationPriceDisplayRow(
            reference, false, factor, priceDecimalPlaces: 4);
        Assert.Equal(expected, displayed.EffectiveUnitPrice);
        Assert.Equal(expected.ToString("C4"), displayed.EffectiveUnitPriceText);
    }

    [Theory]
    [InlineData(QuotationAggregationMethod.Mean)]
    [InlineData(QuotationAggregationMethod.Median)]
    public void MedicationBasket_TruncatesAverageAndEvenMedianToFourPlaces(QuotationAggregationMethod method)
    {
        var line = Line("Medicamento", 100m, "unidade");
        var manual = Manual(line, "Medicamentos", "a", "b") with { AggregationMethod = method };
        var basket = new QuotationAnalyzer(Today).Analyze(line,
            [Reference("a", "ca", "11222333000181", 0.1234m), Reference("b", "cb", "11222333000181", 0.1235m)],
            [manual], priceDecimalPlaces: 4).Baskets.Single(value => value.IsManual);
        Assert.Equal(0.1234m, basket.AveragePrice);
        Assert.Equal(0.1234m, basket.MedianPrice);
        Assert.Equal(0.1234m, basket.AdoptedPrice);
        Assert.Equal(0.1234m, basket.MinimumPrice);
        Assert.Equal(0.1235m, basket.MaximumPrice);
        var display = new PNCPKing.App.ViewModels.QuotationBasketDisplay(basket, priceDecimalPlaces: 4);
        Assert.Equal(0.1234m.ToString("C4"), display.AdoptedPriceText);
        Assert.Equal(0.1235m.ToString("C4"), display.MaximumPriceText);
    }

    [Fact]
    public async Task MedicationMode_PersistsPerProjectAndRequiresReconfirmationWithoutLosingOriginalPrices()
    {
        await using var database = await TestDatabase.CreateAsync();
        var repository = new SqliteQuotationRepository(database.Repository.DatabasePath);
        var service = new QuotationService(repository, new QuotationAnalyzer(Today));
        var project = await service.CreateProjectAsync("Medicamentos");
        var other = await service.CreateProjectAsync("Outros materiais");
        Assert.False(project.IsMedication);
        var input = new QuotationLineInput("Café torrado", 100m, "pacote", null, null);
        var rows = new[] { Row("a", "11222333000181", 0.1234m), Row("b", "60701190000104", 0.1235m) };
        var analysis = await service.CaptureSampleAsync(project.Id, null, input, rows);
        var basket = analysis.Baskets.First();
        await service.ConfirmBasketAsync(analysis, basket.Key);
        var otherAnalysis = await service.CaptureSampleAsync(other.Id, null, input, rows);
        await service.ConfirmBasketAsync(otherAnalysis, otherAnalysis.Baskets.First().Key);

        await service.SetProjectMedicationAsync(project.Id, true);
        var reopened = new QuotationService(new SqliteQuotationRepository(database.Repository.DatabasePath), new QuotationAnalyzer(Today));
        var report = await reopened.GetReportAsync(project.Id);
        Assert.True(report.Project.IsMedication);
        analysis = Assert.Single(report.Lines);
        Assert.False(analysis.Line.SelectionConfirmed);
        Assert.Equal(basket.Key, analysis.Line.SelectedBasketKey);
        Assert.Equal(4, analysis.PriceDecimalPlaces);
        Assert.Equal(0.1234m, analysis.SelectedBasket!.AdoptedPrice);
        Assert.All(analysis.SelectedBasket.PriceEntries, entry => Assert.Equal(entry.Reference.UnitPrice, entry.EffectiveUnitPrice));
        var otherReport = await reopened.GetReportAsync(other.Id);
        Assert.False(otherReport.Project.IsMedication);
        Assert.True(Assert.Single(otherReport.Lines).Line.SelectionConfirmed);
        Assert.Equal(0.12m, otherReport.Lines[0].SelectedBasket!.AdoptedPrice);

        await reopened.ConfirmBasketAsync(analysis, basket.Key);
        await reopened.SetProjectMedicationAsync(project.Id, true);
        Assert.True((await reopened.GetAnalysisAsync(project.Id, analysis.Line.Id))!.Line.SelectionConfirmed);
        await reopened.SetProjectMedicationAsync(project.Id, false);
        analysis = (await reopened.GetAnalysisAsync(project.Id, analysis.Line.Id))!;
        Assert.False(analysis.Line.SelectionConfirmed);
        Assert.Equal(0.12m, analysis.SelectedBasket!.AdoptedPrice);
        Assert.Equal(new[] { 0.1234m, 0.1235m }, analysis.References.Select(reference => reference.UnitPrice).Order().ToArray());
        await reopened.SetProjectMedicationAsync(project.Id, true);
        Assert.Equal(0.1234m, (await reopened.GetAnalysisAsync(project.Id, analysis.Line.Id))!.SelectedBasket!.AdoptedPrice);

        var empty = await reopened.CreateLineAsync(project.Id, input);
        Assert.Equal(4, empty.PriceDecimalPlaces);
        var captured = await reopened.CaptureSampleAsync(project.Id, empty.Line.Id, input, rows);
        Assert.Equal(4, captured.PriceDecimalPlaces);
        var manual = await reopened.SaveManualBasketAsync(project.Id, null, input, null, "Nova cesta", rows);
        Assert.Equal(4, manual.Analysis.PriceDecimalPlaces);
    }

    [Theory]
    [InlineData(false, QuotationAggregationMethod.Mean)]
    [InlineData(true, QuotationAggregationMethod.Mean)]
    [InlineData(true, QuotationAggregationMethod.Median)]
    public async Task MedicationWorkbook_PreservesValuesFormatsAndCalculatedResults(bool manual, QuotationAggregationMethod method)
    {
        await using var database = await TestDatabase.CreateAsync();
        var project = new QuotationProject(Guid.NewGuid(), "Medicamentos", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            IsMedication = true
        };
        var line = Line("Café torrado", 100m, "pacote");
        var references = new[]
        {
            Reference("a", "ca", "11222333000181", manual ? 0.2468m : 0.1234m),
            Reference("b", "cb", "60701190000104", 0.1235m),
            Reference("c", "cc", "33000167000101", 0.1236m)
        };
        var manualBasket = Manual(line, "Convertida", "a", "b", "c") with
        {
            AggregationMethod = method,
            ConversionFactors = new Dictionary<string, decimal> { ["a"] = 0.5m }
        };
        var analysis = new QuotationAnalyzer(Today).Analyze(line, references, manual ? [manualBasket] : [], 4);
        analysis = Confirm(analysis, analysis.Baskets.First(value => value.IsManual == manual));
        var path = Path.Combine(database.Directory, "medicamentos.xlsx");
        await new QuotationWorkbookService().ExportAsync(path, new QuotationProjectReport(project, [analysis]), "Responsável");
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Assert.Equal(new[] { 0.1234m, 0.1235m, 0.1236m },
            sheet.Range("F6:F8").Cells().Select(cell => cell.GetValue<decimal>()).ToArray());
        Assert.Equal("R$ #,##0.0000", sheet.Cell("F6").Style.NumberFormat.Format);
        Assert.Equal("R$ #,##0.0000", sheet.Cell("G6").Style.NumberFormat.Format);
        Assert.Equal("R$ #,##0.0000", sheet.Cell("C9").Style.NumberFormat.Format);
        Assert.Contains(",4)", sheet.Cell("G6").FormulaA1);
        Assert.Contains(",4)", sheet.Cell("C9").FormulaA1);
        Assert.Equal(0.1235m, sheet.Cell("G6").GetValue<decimal>());
        Assert.Equal(analysis.SelectedBasket!.AdoptedPrice, sheet.Cell("C9").GetValue<decimal>());
        var referenceSheet = workbook.Worksheet("Referências");
        Assert.Equal(0.1234m, referenceSheet.Cell("G2").GetValue<decimal>());
        Assert.Equal("R$ #,##0.0000", referenceSheet.Cell("G2").Style.NumberFormat.Format);
        Assert.Equal(0.1235m, referenceSheet.Cell("W2").GetValue<decimal>());
        Assert.Equal("R$ #,##0.0000", referenceSheet.Cell("W2").Style.NumberFormat.Format);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MedicationWorkbook_FallbackPreservesSubCentPrices(bool basketWithoutEntries)
    {
        await using var database = await TestDatabase.CreateAsync();
        var project = new QuotationProject(Guid.NewGuid(), "Medicamentos", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { IsMedication = true };
        var line = Line("Café torrado", 100m, "pacote");
        var reference = Reference("a", "ca", "11222333000181", 0.0001m);
        var manual = Manual(line, "Única referência", "a");
        var analysis = new QuotationAnalyzer(Today).Analyze(line, [reference], basketWithoutEntries ? [manual] : [], 4);
        if (basketWithoutEntries)
        {
            var basket = analysis.Baskets.Single() with { PriceEntries = [] };
            analysis = Confirm(analysis with { Baskets = [basket] }, basket);
        }
        var path = Path.Combine(database.Directory, "subcentavo.xlsx");
        await new QuotationWorkbookService().ExportAsync(path, new QuotationProjectReport(project, [analysis]), "Responsável");
        using var workbook = new XLWorkbook(path);
        Assert.Equal(0.0001m, workbook.Worksheet(1).Cell("F6").GetValue<decimal>());
        Assert.Equal("R$ #,##0.0000", workbook.Worksheet(1).Cell("F6").Style.NumberFormat.Format);
        if (basketWithoutEntries)
            Assert.Equal(0.0001m, workbook.Worksheet("Referências").Cell("G2").GetValue<decimal>());
    }

    private static QuotationLine Line(string description, decimal quantity, string unit) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = Guid.NewGuid(),
        Description = description,
        RequestedQuantity = quantity,
        RequestedUnit = unit,
        SampleVersion = 1,
        SampledAt = DateTimeOffset.UtcNow
    };

    private static QuotationManualBasket Manual(
        QuotationLine line,
        string name,
        params string[] referenceIds) => new()
    {
        Id = Guid.NewGuid(),
        LineId = line.Id,
        Name = name,
        ReferenceIds = referenceIds,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    private static QuotationLineAnalysis Confirm(
        QuotationLineAnalysis analysis,
        QuotationBasket basket) => analysis with
    {
        Line = analysis.Line with
        {
            SelectedBasketKey = basket.Key,
            SelectionConfirmed = true
        }
    };

    [Fact]
    public async Task AddingPncpPricesKeepsExistingMembersAndTheirConversionsOnConcurrentOrRepeatedClicks()
    {
        await using var db = await TestDatabase.CreateAsync();
        var repo = new SqliteQuotationRepository(db.Repository.DatabasePath);
        var service = new QuotationService(repo, new QuotationAnalyzer());
        var project = await repo.CreateProjectAsync("Inclusão manual");
        var id = Guid.NewGuid();
        var prices = new[] { "a", "b", "c" }.Select(key =>
            Reference(key, $"compra-{key}", "11222333000181", 10m) with { LineId = id }).ToArray();
        await repo.SaveSampleAsync(project.Id, id, new("Café torrado pacote", 10, "pacote", null, null), prices);
        var basket = await repo.SaveManualBasketAsync(id, null, "Manual", ["a"]);
        await repo.SetManualBasketPriceDivisorAsync(basket.Id, "a", 2m);
        await Task.WhenAll(Task.Run(() => service.AddManualBasketReferenceAsync(id, basket.Id, "b")),
            Task.Run(() => service.AddManualBasketReferenceAsync(id, basket.Id, "c")));
        await repo.ConfirmBasketAsync(id, basket.Key);
        var repeated = await service.AddManualBasketReferenceAsync(id, basket.Id, "b");
        Assert.Equal(["a", "b", "c"], repeated.ReferenceIds.Order().ToArray());
        Assert.Equal(2m, repeated.PriceDivisors["a"]);
        Assert.True((await repo.GetLineAsync(project.Id, id))!.SelectionConfirmed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddManualBasketReferenceAsync(id, basket.Id, "ausente"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddManualBasketReferenceAsync(Guid.NewGuid(), basket.Id, "a"));
    }

    private static QuotationReference Reference(
        string id,
        string contractId,
        string cnpj,
        decimal price,
        string description = "Café torrado pacote",
        string unit = "pacote",
        decimal? quantity = 100m,
        DateOnly? date = null) => new()
    {
        Id = id,
        LineId = Guid.NewGuid(),
        ContractId = contractId,
        ItemNumber = 1,
        ResultSequence = 1,
        SupplierName = $"Fornecedor {id}",
        SupplierTaxId = cnpj,
        HomologatedQuantity = quantity,
        UnitPrice = price,
        ResultDate = date ?? Today.AddDays(-20),
        ItemDescription = description,
        ItemUnit = unit,
        ItemRequestedQuantity = quantity,
        Organization = "Órgão de Teste",
        Municipality = "Ribeirão Preto",
        Uf = "SP",
        DistanceFromRibeiraoKilometers = 0,
        PublicationDate = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero),
        PortalUrl = "https://pncp.gov.br/app/editais/teste/2026/1"
    };

    private static ItemSearchRow Row(string contractId, string cnpj, decimal price)
    {
        var contract = RepositorySearchTests.Contract(contractId, "Aquisição de café torrado", "SP", 1) with
        {
            Cnpj = "11222333000181",
            Municipality = "Ribeirão Preto",
            MunicipalityIbgeCode = "3543402"
        };
        var item = new ProcurementItem
        {
            ContractId = contractId,
            ItemNumber = 1,
            Description = "Café torrado pacote",
            Unit = "pacote",
            RequestedQuantityScaled = DecimalScale.ToScaled(100m),
            HasResult = true,
            HydrationStatus = ItemHydrationStatus.Complete
        };
        var result = new HomologationResult
        {
            ContractId = contractId,
            ItemNumber = 1,
            ResultSequence = 1,
            SupplierName = $"Fornecedor {contractId}",
            SupplierTaxId = cnpj,
            SupplierMunicipality = "Sertãozinho",
            SupplierUf = "SP",
            HomologatedQuantityScaled = DecimalScale.ToScaled(100m),
            HomologatedUnitValueScaled = DecimalScale.ToScaled(price),
            ResultDate = Today.AddDays(-20),
            ResultStatusId = 1,
            ResultStatusName = "Informado"
        };
        return new ItemSearchRow(contract, item, result, ItemSearchPriceState.Homologated, "Preço homologado", true);
    }
}
