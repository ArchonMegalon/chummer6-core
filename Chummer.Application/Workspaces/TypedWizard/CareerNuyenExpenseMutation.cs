using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces.TypedWizard;

internal static class CareerNuyenExpenseMutation
{
    public static string Apply(
        string xml,
        WorkspaceNuyenExpenseEdit request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ExpectedExpense);
        (decimal currentNuyen, IReadOnlyList<CharacterCareerNuyenExpenseEntry> expenses)
            = CareerNuyenExpenseEditorProjector.ProjectState(xml);
        if (currentNuyen != request.ExpectedAvailableNuyen)
        {
            throw new InvalidOperationException(
                "The runner's Nuyen balance changed while the expense editor was open.");
        }
        CharacterCareerNuyenExpenseEntry[] matches = expenses
            .Where(entry => entry.ExpenseId == request.ExpectedExpense.ExpenseId)
            .Take(2)
            .ToArray();
        if (matches.Length != 1 || matches[0] != request.ExpectedExpense)
        {
            throw new InvalidOperationException(
                "The selected Nuyen expense changed or disappeared while the editor was open.");
        }
        if (!CharacterCareerNuyenExpenseEditRules.TryEdit(
                matches[0],
                request.Amount,
                request.Reason,
                request.ExpenseDateLocal,
                out CharacterCareerNuyenExpenseEditResult? edit)
            || edit is null)
        {
            throw new InvalidOperationException(
                "The submitted Nuyen expense edit violates Chummer5's amount, date, or reason rules.");
        }

        System.Xml.XmlConvert.VerifyXmlChars(request.Reason);
        if (edit.Expense == matches[0])
            throw new InvalidOperationException("The Nuyen expense is unchanged.");
        XDocument document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement root = document.Root is { Name.LocalName: "character" }
            ? document.Root
            : throw new InvalidOperationException("Workspace XML must use <character> as the root node.");
        XElement[] targets = (root.Element("expenses")?.Elements("expense") ?? [])
            .Where(expense =>
                Guid.TryParse(expense.Elements("guid").SingleOrDefault()?.Value.Trim(), out Guid id)
                && id == edit.Expense.ExpenseId)
            .Take(2)
            .ToArray();
        if (targets.Length != 1)
        {
            throw new InvalidOperationException("The selected Nuyen expense identity is ambiguous.");
        }
        var allIds = (root.Element("expenses")?.Elements("expense") ?? [])
            .Select(e => e.Elements("guid").ToArray()).ToArray();
        if (allIds.Any(ids => ids.Length != 1 || !Guid.TryParse(ids[0].Value, out var id) || id == Guid.Empty)
            || allIds.Select(ids => Guid.Parse(ids[0].Value)).Distinct().Count() != allIds.Length)
            throw new InvalidOperationException("The saved expense identities are invalid or ambiguous.");
        XElement target = targets[0];
        target.Elements("date").Single().Value = edit.Expense.ExpenseDateLocal.ToString("s", CultureInfo.InvariantCulture);
        XElement reason = target.Elements("reason").SingleOrDefault() ?? new XElement("reason");
        reason.Value = edit.Expense.Reason;
        if (reason.Parent is null)
        {
            target.Add(reason);
        }
        if (edit.Expense.Amount != request.ExpectedExpense.Amount)
        {
            target.Elements("amount").Single().Value = edit.Expense.Amount.ToString(CultureInfo.InvariantCulture);
            EnsureElement(root, "nuyen").Value = checked(currentNuyen + edit.NuyenDelta)
                .ToString(CultureInfo.InvariantCulture);
        }
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        document.Save(writer, SaveOptions.DisableFormatting);
        string result = writer.ToString();
        var projected = CareerNuyenExpenseEditorProjector.ProjectState(result);
        if (projected.Nuyen != checked(currentNuyen + edit.NuyenDelta)
            || !projected.Expenses.SequenceEqual(expenses.Select(e => e.ExpenseId == edit.Expense.ExpenseId ? edit.Expense : e)))
            throw new InvalidOperationException("The serialized Nuyen expense edit changed its balance or record authority.");
        return result;
    }

    private static XElement EnsureElement(XElement parent, string name)
    {
        var elements = parent.Elements(name).Take(2).ToArray();
        if (elements.Length > 1) throw new InvalidOperationException("Duplicate " + name + ".");
        if (elements.Length == 1) return elements[0];
        var value = new XElement(name);
        parent.Add(value);
        return value;
    }
}
