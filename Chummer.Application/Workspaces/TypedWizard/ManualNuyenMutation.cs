using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces.TypedWizard;

// A closed domain mutation used only inside the owner-bound current workspace
// transaction. The transaction supplies retained source authority and persists
// the resulting document, source readmission and receipt together.
internal static class ManualNuyenMutation
{
    public static string Apply(string xml, WorkspaceManualNuyenEdit request,
        Guid operationId, ICharacterSourceDataResolver retainedSources)
    {
        if (operationId == Guid.Empty || request.Reason is null
            || request.Reason.Length > CharacterCareerManualNuyenRules.MaximumReasonLength)
            throw new InvalidOperationException("Manual Nuyen identity or reason is invalid.");
        XmlConvert.VerifyXmlChars(request.Reason);
        DateTime expenseDate = DateTime.SpecifyKind(request.ExpenseDateLocal, DateTimeKind.Unspecified);
        if (expenseDate < new DateTime(1753, 1, 1) || expenseDate > new DateTime(9998, 12, 31, 23, 59, 59))
            throw new InvalidOperationException("Manual Nuyen expense date is outside Chummer5's supported range.");
        if (!request.KarmaNuyenExchange && request.ForceCareerVisible)
            throw new InvalidOperationException("Force Career visibility is available only for Karma/Nuyen exchange.");

        var current = ProjectState(xml, retainedSources);
        if (current != request.ExpectedState)
            throw new InvalidOperationException("The runner's Karma, Nuyen, or retained exchange profile changed.");
        if (!CharacterCareerManualNuyenRules.TryQuote(current, request.Action, request.Amount, request.Percent,
                request.KarmaNuyenExchange, out var quote) || quote is null)
            throw new InvalidOperationException("The manual Nuyen amount or available balance is invalid.");

        var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        var expenses = EnsureElement(root, "expenses");
        // Stable identities make preview/commit deterministic and keep a retry
        // bound to the original receipt. Never mint a fresh expense on retry.
        Guid karmaId = WorkspaceWizardTransaction.OperationIdentity(
            new CharacterWorkspaceId(operationId.ToString("D")), 1, request);
        var existingIds = expenses.Elements("expense").Select(e => e.Elements("guid").ToArray()).ToArray();
        if (existingIds.Any(ids => ids.Length != 1 || !Guid.TryParse(ids[0].Value, out var id)
                || id == Guid.Empty || id == operationId || request.KarmaNuyenExchange && id == karmaId)
            || existingIds.Select(ids => Guid.Parse(ids[0].Value)).Distinct().Count() != existingIds.Length
            || request.KarmaNuyenExchange && karmaId == operationId)
            throw new InvalidOperationException("The saved expense identities are invalid or already used.");

        EnsureElement(root, "nuyen").Value = quote.UpdatedNuyen.ToString(CultureInfo.InvariantCulture);
        if (request.KarmaNuyenExchange)
            EnsureElement(root, "karma").Value = quote.UpdatedKarma.ToString(CultureInfo.InvariantCulture);
        Insert(expenses, Expense(operationId, expenseDate, quote.NuyenExpenseAmount, request.Reason,
            "Nuyen", request.Action == CharacterCareerManualNuyenAction.Gain && request.Refund, false,
            "ImproveAttribute", request.Action == CharacterCareerManualNuyenAction.Gain ? "ManualAdd" : "ManualSubtract"));
        if (request.KarmaNuyenExchange)
            Insert(expenses, Expense(karmaId, expenseDate, quote.KarmaExpenseAmount, request.Reason,
                "Karma", request.Refund, request.ForceCareerVisible, "ManualSubtract", "AddCyberware"));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        document.Save(writer, SaveOptions.DisableFormatting);
        return writer.ToString();
    }

    private static XElement Expense(Guid id, DateTime date, decimal amount, string reason,
        string type, bool refund, bool visible, string karmaType, string nuyenType)
        => new("expense", new XElement("guid", id.ToString("D")),
            new XElement("date", date.ToString("s", CultureInfo.InvariantCulture)),
            new XElement("amount", amount.ToString(CultureInfo.InvariantCulture)),
            new XElement("reason", reason), new XElement("type", type),
            new XElement("refund", refund ? "True" : "False"),
            new XElement("forcecareervisible", visible ? "True" : "False"),
            new XElement("undo", new XElement("karmatype", karmaType), new XElement("nuyentype", nuyenType),
                new XElement("objectid"), new XElement("qty", "0"), new XElement("extra")));

    private static void Insert(XElement expenses, XElement expense)
    {
        DateTime date = ExpenseDate(expense);
        // Validate all original rows, including those after the insertion point.
        var rows = expenses.Elements("expense").Select(e => (Element: e, Date: ExpenseDate(e))).ToArray();
        var next = rows.FirstOrDefault(e => e.Date > date).Element;
        if (next is null) expenses.Add(expense);
        else next.AddBeforeSelf(expense);
    }

    private static DateTime ExpenseDate(XElement expense)
    {
        var dates = expense.Elements("date").Take(2).ToArray();
        if (dates.Length != 1 || !DateTime.TryParseExact(dates[0].Value.Trim(), "s",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidOperationException("Manual Nuyen requires exact saved expense dates.");
        return date;
    }

    private static XElement EnsureElement(XElement parent, string name)
    {
        var elements = parent.Elements(name).Take(2).ToArray();
        if (elements.Length > 1) throw new InvalidOperationException("Duplicate saved " + name + ".");
        if (elements.Length == 1) return elements[0];
        var value = new XElement(name);
        parent.Add(value);
        return value;
    }

    internal static CharacterCareerManualNuyenState ProjectState(
        string xml,
        ICharacterSourceDataResolver? sourceDataResolver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        XDocument document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement root = document.Root is { Name.LocalName: "character" }
            ? document.Root
            : throw new InvalidOperationException("Workspace XML must use <character> as the root node.");
        bool created = ReadRequiredBool(root, "created");
        int availableKarma = ReadOptionalInt(root, "karma");
        decimal availableNuyen = ReadOptionalDecimal(root, "nuyen");

        decimal? workingForPeopleRate = null;
        decimal? workingForManRate = null;
        ICharacterSourceDataContext? sourceData = sourceDataResolver?.TryCreateContext(xml);
        if (sourceData is not null
            && sourceData.TryResolveKarmaNuyenExchangeRates(
                out decimal resolvedWorkingForPeopleRate,
                out decimal resolvedWorkingForManRate))
        {
            workingForPeopleRate = resolvedWorkingForPeopleRate;
            workingForManRate = resolvedWorkingForManRate;
        }

        if (!CharacterCareerManualNuyenRules.TryProject(
                created,
                availableKarma,
                availableNuyen,
                workingForPeopleRate,
                workingForManRate,
                out CharacterCareerManualNuyenState? state)
            || state is null)
        {
            throw new InvalidOperationException(
                "The saved runner and settings profile do not prove the exact Chummer5 manual-Karma exchange rules.");
        }
        return state;
    }

    private static bool ReadRequiredBool(XElement root, string name)
    {
        XElement[] values = root.Elements(name).Take(2).ToArray();
        if (values.Length != 1 || !bool.TryParse(values[0].Value.Trim(), out bool value))
        {
            throw new InvalidOperationException($"The saved runner has an invalid or duplicate <{name}> value.");
        }
        return value;
    }

    private static int ReadOptionalInt(XElement root, string name)
    {
        XElement[] values = root.Elements(name).Take(2).ToArray();
        if (values.Length == 0)
        {
            return 0;
        }
        if (values.Length != 1
            || !int.TryParse(values[0].Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            throw new InvalidOperationException($"The saved runner has an invalid or duplicate <{name}> value.");
        }
        return value;
    }

    private static decimal ReadOptionalDecimal(XElement root, string name)
    {
        XElement[] values = root.Elements(name).Take(2).ToArray();
        if (values.Length == 0)
        {
            return 0m;
        }
        if (values.Length != 1
            || !decimal.TryParse(
                values[0].Value.Trim(),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out decimal value))
        {
            throw new InvalidOperationException($"The saved runner has an invalid or duplicate <{name}> value.");
        }
        return value;
    }
}
