using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Quicklight.Core.Docs.Formats;

/// <summary>A new, empty Word document: A4, the default styles (Normal, Heading1–9, Title, ListBullet, ListNumber, TableGrid) and bullet/number lists.</summary>
static class DocxTemplate
{
    public static byte[] Build(string? title)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new W.Body();
            if (title is not null)
                body.Append(new W.Paragraph(new W.ParagraphProperties(new W.ParagraphStyleId { Val = "Title" }),
                    new W.Run(new W.Text(OpenXmlText.XmlSafe(title)) { Space = SpaceProcessingModeValues.Preserve })));
            body.Append(new W.SectionProperties(new W.PageSize { Width = 11906, Height = 16838 },
                new W.PageMargin { Top = 1440, Right = 1440, Bottom = 1440, Left = 1440, Header = 708, Footer = 708, Gutter = 0 }));
            main.Document = new W.Document(body);
            main.AddNewPart<StyleDefinitionsPart>().Styles = Styles();
            main.AddNewPart<NumberingDefinitionsPart>().Numbering = Numbering();
        }
        return ms.ToArray();
    }

    static W.Style Para(string id, string name, string? basedOn, W.StyleParagraphProperties? pPr = null, W.StyleRunProperties? rPr = null, bool isDefault = false)
    {
        var s = new W.Style(new W.StyleName { Val = name }) { Type = W.StyleValues.Paragraph, StyleId = id };
        if (isDefault) s.Default = true;
        if (basedOn is not null) s.Append(new W.BasedOn { Val = basedOn }, new W.NextParagraphStyle { Val = id.StartsWith("Heading") || id == "Title" ? "Normal" : id });
        s.Append(new W.PrimaryStyle());
        if (pPr is not null) s.Append(pPr);
        if (rPr is not null) s.Append(rPr);
        return s;
    }

    static W.Style Heading(int level)
    {
        int size = level switch { 1 => 32, 2 => 26, 3 => 24, _ => 22 };
        return Para($"Heading{level}", $"heading {level}", "Normal",
            new W.StyleParagraphProperties(new W.KeepNext(), new W.KeepLines(), new W.SpacingBetweenLines { Before = level == 1 ? "360" : "200", After = "80" }, new W.OutlineLevel { Val = level - 1 }),
            new W.StyleRunProperties(new W.Bold(), new W.BoldComplexScript(), new W.FontSize { Val = size.ToString() }, new W.FontSizeComplexScript { Val = size.ToString() }));
    }

    static W.Style List(string id, string name, int numId) => Para(id, name, "Normal",
        new W.StyleParagraphProperties(new W.NumberingProperties(new W.NumberingLevelReference { Val = 0 }, new W.NumberingId { Val = numId }), new W.ContextualSpacing()));

    static W.Styles Styles()
    {
        var styles = new W.Styles(
            new W.DocDefaults(
                new W.RunPropertiesDefault(new W.RunPropertiesBaseStyle(
                    new W.RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", EastAsia = "맑은 고딕", ComplexScript = "Times New Roman" },
                    new W.FontSize { Val = "22" }, new W.FontSizeComplexScript { Val = "22" },
                    new W.Languages { Val = "en-US", EastAsia = "ko-KR" })),
                new W.ParagraphPropertiesDefault(new W.ParagraphPropertiesBaseStyle(new W.SpacingBetweenLines { After = "160", Line = "259", LineRule = W.LineSpacingRuleValues.Auto }))));
        styles.Append(Para("Normal", "Normal", null, isDefault: true));
        for (int level = 1; level <= 9; level++) styles.Append(Heading(level));
        styles.Append(Para("Title", "Title", "Normal",
            new W.StyleParagraphProperties(new W.SpacingBetweenLines { After = "120" }, new W.ContextualSpacing()),
            new W.StyleRunProperties(new W.FontSize { Val = "56" }, new W.FontSizeComplexScript { Val = "56" })));
        styles.Append(List("ListBullet", "List Bullet", 1), List("ListNumber", "List Number", 2));
        styles.Append(new W.Style(new W.StyleName { Val = "Normal Table" }, new W.PrimaryStyle()) { Type = W.StyleValues.Table, StyleId = "TableNormal", Default = true });
        styles.Append(new W.Style(new W.StyleName { Val = "Table Grid" }, new W.BasedOn { Val = "TableNormal" }, new W.PrimaryStyle(), new W.StyleTableProperties(GridBorders()))
        { Type = W.StyleValues.Table, StyleId = "TableGrid" });
        return styles;
    }

    /// <summary>Single thin lines on every edge and between all cells.</summary>
    public static W.TableBorders GridBorders() => new(
        Edge<W.TopBorder>(), Edge<W.LeftBorder>(), Edge<W.BottomBorder>(), Edge<W.RightBorder>(), Edge<W.InsideHorizontalBorder>(), Edge<W.InsideVerticalBorder>());

    static T Edge<T>() where T : W.BorderType, new() => new() { Val = W.BorderValues.Single, Size = 4, Space = 0, Color = "auto" };

    static W.Numbering Numbering()
    {
        static W.AbstractNum List(int id, W.NumberFormatValues format, string text) => new(
            new W.MultiLevelType { Val = W.MultiLevelValues.HybridMultilevel },
            new W.Level(new W.StartNumberingValue { Val = 1 }, new W.NumberingFormat { Val = format }, new W.LevelText { Val = text },
                new W.LevelJustification { Val = W.LevelJustificationValues.Left },
                new W.PreviousParagraphProperties(new W.Indentation { Left = "720", Hanging = "360" })) { LevelIndex = 0 }) { AbstractNumberId = id };
        return new W.Numbering(
            List(0, W.NumberFormatValues.Bullet, "•"), List(1, W.NumberFormatValues.Decimal, "%1."),
            new W.NumberingInstance(new W.AbstractNumId { Val = 0 }) { NumberID = 1 },
            new W.NumberingInstance(new W.AbstractNumId { Val = 1 }) { NumberID = 2 });
    }
}
