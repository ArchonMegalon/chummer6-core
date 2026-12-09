using System.Reflection;
using Chummer.Android.Native;
using Chummer.Contracts.Characters;
using Microsoft.Maui.Controls;

internal static partial class AfterRunAuthorityHarness
{
    private static async Task ReviewRiggerSelection1855(NativePageBase page, Type pageType, IssuedPageUiContext ui, bool autosoft)
    {
        string prefix = autosoft ? "drone-autosoft-" : "weapon-swap-";
        FieldInfo Field(string name) => pageType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        // Exercise the real supported choice and review, not only
        // the existence of a picker. Cancel keeps the saved snapshot
        // available to the following lifetime/reopen checks.
        var choice = IssuedElements(page).OfType<Picker>().Single(p => p.AutomationId == prefix + "inventory");
        Require(choice.Items.Count > 0, "The owned inventory choice must be visible.");
        choice.SelectedIndex = -1;
        choice = IssuedElements(page).OfType<Picker>().Single(p => p.AutomationId == prefix + "inventory");
        choice.SelectedIndex = 0;
        var reviewButton = IssuedElements(page).OfType<Button>().Single(b => b.AutomationId == prefix + "review");
        Require(reviewButton.IsEnabled, "The supported saved equipment must be reviewable.");
        await ClickLoadout10819(ui, reviewButton);
        var command = (CharacterCareerGearEquipmentCommand?)Field("_review").GetValue(page);
        Require(command is not null && (autosoft
            ? command.Autosoft is { Copy.Rating: 3 } software && software.Copy.Model == "MCT-Nissan Roto-drone (Medium)"
                && IssuedElements(page).OfType<Label>().Any(l => l.Text?.Contains(software.Copy.Name) == true)
            : command.WeaponSwap is { } mounted && mounted.Mounted.Name == "Colt America L36"
                && IssuedElements(page).OfType<Label>().Any(l => l.Text?.Contains("Return to inventory: Colt America L36") == true)),
            "Review must display the actual mounted weapon or selected model-specific software.");
        Require(IssuedElements(page).OfType<Button>().Any(b => b.AutomationId == prefix + "confirm" && b.IsEnabled),
            "The real Core review must expose its confirmation.");
        await ClickLoadout10819(ui, IssuedElements(page).OfType<Button>().Single(b => b.AutomationId == prefix + "cancel"));
        Console.WriteLine("PASS " + prefix + "actual owned selection and Core-backed review/cancel preserve saved equipment");
    }
}
