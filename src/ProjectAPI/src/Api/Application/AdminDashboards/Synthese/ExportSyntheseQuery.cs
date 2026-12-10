using ClosedXML.Excel;

namespace ProjectAPI.Api.Application.AdminDashboards.Synthese;

/// <summary>
/// The Synthèse as an Excel workbook: one summary sheet (one row per
/// building, a subtotal per project and a grand total), the same figures as
/// the Synthèse page. Values are written as numbers so the sales team can
/// keep working on them in Excel.
/// </summary>
public class ExportSyntheseQuery : IRequest<byte[]>
{
    public Guid? ProjectId { get; set; }
}

public class ExportSyntheseHandler : IRequestHandler<ExportSyntheseQuery, byte[]>
{
    private static readonly string[] Headers =
    {
        "Projet", "Immeuble", "Logements", "Disponibles", "Réservés", "Vendus", "Bloqués",
        "Sans prix", "CA à faire (MAD)", "CA vendu (MAD)", "Taux de vente",
    };

    private const string Navy = "#13203A";
    private const string Gold = "#B8913E";

    private readonly IMediator _mediator;

    public ExportSyntheseHandler(IMediator mediator)
    {
        _mediator = mediator;
    }

    public async Task<byte[]> Handle(ExportSyntheseQuery request, CancellationToken ct)
    {
        var synthese = await _mediator.Send(new GetSyntheseQuery { ProjectId = request.ProjectId }, ct);

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Synthèse");

        ws.Cell(1, 1).Value = "Synthèse du stock et des ventes";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(15).Font.SetFontColor(XLColor.FromHtml(Navy));
        var morocco = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Morocco Standard Time" : "Africa/Casablanca");
        ws.Cell(2, 1).Value = $"Données au {TimeZoneInfo.ConvertTimeFromUtc(synthese.GeneratedAt, morocco):dd/MM/yyyy HH:mm}. "
            + "CA à faire = prix des logements non vendus (bloqués compris). CA vendu = ventes finalisées chez le notaire.";
        ws.Cell(2, 1).Style.Font.SetFontColor(XLColor.FromHtml("#5B6475")).Font.SetItalic();

        const int headerRow = 4;
        for (var i = 0; i < Headers.Length; i++) ws.Cell(headerRow, i + 1).Value = Headers[i];
        var header = ws.Range(headerRow, 1, headerRow, Headers.Length);
        header.Style.Font.SetBold().Font.SetFontColor(XLColor.White)
            .Fill.SetBackgroundColor(XLColor.FromHtml(Navy))
            .Alignment.SetVertical(XLAlignmentVerticalValues.Center).Alignment.SetWrapText();
        ws.Row(headerRow).Height = 30;

        var row = headerRow + 1;
        foreach (var project in synthese.Projects)
        {
            var name = project.IsArchived ? $"{project.ProjectName} (archivé)" : project.ProjectName;
            foreach (var building in project.Buildings)
            {
                Write(ws, row, name, building.ImmeubleName, building.Figures);
                row++;
            }
            Write(ws, row, name, "Total projet", project.Totals);
            ws.Range(row, 1, row, Headers.Length).Style.Font.SetBold()
                .Fill.SetBackgroundColor(XLColor.FromHtml("#F3EEE2"))
                .Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(XLColor.FromHtml(Gold));
            row++;
        }

        if (synthese.Projects.Count > 1)
        {
            Write(ws, row, "Tous les projets", "Total général", synthese.Totals);
            ws.Range(row, 1, row, Headers.Length).Style.Font.SetBold().Font.SetFontColor(XLColor.White)
                .Fill.SetBackgroundColor(XLColor.FromHtml(Navy));
            row++;
        }

        if (row == headerRow + 1)
        {
            ws.Cell(row, 1).Value = "Aucun logement dans ce périmètre.";
            row++;
        }

        ws.Range(headerRow + 1, 3, Math.Max(row - 1, headerRow + 1), 8).Style.NumberFormat.Format = "#,##0";
        ws.Range(headerRow + 1, 9, Math.Max(row - 1, headerRow + 1), 10).Style.NumberFormat.Format = "#,##0";
        ws.Range(headerRow + 1, 11, Math.Max(row - 1, headerRow + 1), 11).Style.NumberFormat.Format = "0.0\" %\"";
        ws.Range(headerRow, 1, Math.Max(row - 1, headerRow), Headers.Length).Style
            .Border.SetInsideBorder(XLBorderStyleValues.Hair).Border.SetInsideBorderColor(XLColor.FromHtml("#E6E3DC"))
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorderColor(XLColor.FromHtml("#D2D2CC"));

        ws.Column(1).Width = 30;
        ws.Column(2).Width = 22;
        for (var c = 3; c <= 8; c++) ws.Column(c).Width = 12;
        ws.Column(9).Width = 18;
        ws.Column(10).Width = 18;
        ws.Column(11).Width = 12;
        ws.SheetView.FreezeRows(headerRow);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void Write(IXLWorksheet ws, int row, string project, string building, SyntheseFiguresDto f)
    {
        ws.Cell(row, 1).Value = project;
        ws.Cell(row, 2).Value = building;
        ws.Cell(row, 3).Value = f.TotalUnits;
        ws.Cell(row, 4).Value = f.AvailableUnits;
        ws.Cell(row, 5).Value = f.ReservedUnits;
        ws.Cell(row, 6).Value = f.SoldUnits;
        ws.Cell(row, 7).Value = f.BlockedUnits;
        ws.Cell(row, 8).Value = f.UnpricedUnits;
        ws.Cell(row, 9).Value = f.RemainingValue;
        ws.Cell(row, 10).Value = f.SoldValue;
        ws.Cell(row, 11).Value = f.SoldPct;
    }
}
