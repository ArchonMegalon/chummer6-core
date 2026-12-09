using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private bool ReadLegacyLifestyle10800(XElement saved, XElement source, Guid id, Guid sourceId,
        CharacterCreationLifestylesAuthority authority, string path)
    {
        if (Node(saved, "freegrids") is null && Node(saved, "primarytenant") is null
            && Node(saved, "costforearea") is null) return false;
        Need(Text(root, "gameedition") == "SR5" && Flag(root, "created"), "legacy-lifestyle-edition-or-phase", path);
        var view = new XElement(saved);
        // Desktop Load inverts primarytenant. With no roommates the split has no
        // economic effect; retain the original flag in the owner/digest below.
        bool split = Node(saved, "splitcostwithroommates") is not null ? Flag(saved, "splitcostwithroommates")
            : Node(saved, "primarytenant") is not null ? !Flag(saved, "primarytenant") : Int(saved, "roommates", 0) > 0;
        if (Node(saved, "primarytenant") is not null && Node(saved, "splitcostwithroommates") is not null)
            Need(split == !Flag(saved, "primarytenant"), "legacy-lifestyle-conflicting-split", path);
        view.SetElementValue("splitcostwithroommates", split && Int(saved, "roommates", 0) > 0);
        var ordinary = Node(saved, "lifestylequalities");
        var grids = Node(saved, "freegrids");
        foreach (var container in new[] { ordinary, grids }.Where(c => c is not null))
            Need(!container!.HasAttributes && container.Nodes().All(n => n is XElement e && e.Name == "lifestylequality"
                || n is XText t && string.IsNullOrWhiteSpace(t.Value)), "legacy-lifestyle-child-shape", path);
        foreach (var quality in Node(view, "lifestylequalities")?.Elements() ?? [])
        {
            if (Node(quality, "sourceid") is null && Node(quality, "id") is not null)
                quality.Add(new XElement("sourceid", Id(quality, "id")));
            if (Node(quality, "uselpcost") is null && Node(quality, "contributetolimit") is not null)
                quality.Add(new XElement("uselpcost", Flag(quality, "contributetolimit")));
        }
        Need(CharacterCreationLifestylesService.TryReadConfiguration(view, id, authority, out var config, out _),
            "lifestyle-saved-configuration-invalid", path);
        Need(CharacterCareerLifestyleMaintenanceProjection.TryProject(config, authority, out var projection, out _)
            && projection is not null, "lifestyle-projection-unavailable", path);
        var native = CharacterCreationLifestylesService.BuildLifestyleElement(projection!, null, authority);
        if (Node(saved, "totalmonthlycost") is not null) native.Add(new XElement("totalmonthlycost", projection!.Economics.CostPerIncrement));
        if (Node(saved, "totalcost") is not null) native.Add(new XElement("totalcost", projection!.Economics.TotalCost));
        CompareLegacyLifestyleFields10800(saved, native, path, false, false);
        var remaining = projection!.Configuration.Qualities.ToList();
        foreach (var quality in (ordinary?.Elements() ?? []).Concat(grids?.Elements() ?? []))
        {
            bool legacyGrid = ReferenceEquals(quality.Parent, grids);
            Guid qualityId = Id(quality, "guid");
            Guid qualitySourceId = Node(quality, "sourceid") is not null ? Id(quality, "sourceid") : Id(quality, "id");
            if (Node(quality, "id") is not null) Need(Id(quality, "id") == qualitySourceId, "conflicting-owner-source-identity", path);
            var options = authority.QualityOptions.Where(q => q.SourceId == qualitySourceId).ToArray();
            Need(options.Length == 1, "lifestyle-quality-source-unavailable", path);
            var option = options[0];
            bool builtIn = legacyGrid || Flag(quality, "isfreegrid", false) || Text(quality, "lifestylequalitysource", "") == "BuiltIn";
            var matches = remaining.Where(q => q.OptionId == option.OptionId && q.Extra == Text(quality, "extra", "")
                && q.IsBuiltIn == builtIn && (builtIn || q.InstanceId == qualityId)).ToArray();
            Need(matches.Length == 1 && owners.Count < 4096 && instances.Add(qualityId), "legacy-lifestyle-child-binding", path);
            var selection = matches[0]; remaining.Remove(selection);
            var expected = Node(native, "lifestylequalities")!.Elements().Single(q => Id(q, "guid") == selection.InstanceId);
            var comparison = new XElement(expected); comparison.SetElementValue("guid", qualityId);
            CompareLegacyLifestyleFields10800(quality, comparison, path, true, legacyGrid);
            var qualitySource = ResolveSource("LifestyleQuality", qualitySourceId, quality, path);
            string[] fields = ["id", "name", "translate", "category", "lp", "cost", "multiplier", "multiplierbaseonly",
                "area", "comforts", "security", "areamaximum", "comfortsmaximum", "securitymaximum", "allowed", "source", "page", "altpage"];
            Need(qualitySource.Name == "quality" && !qualitySource.HasAttributes
                && qualitySource.Elements().GroupBy(e => e.Name).All(g => g.Count() == 1)
                && qualitySource.Elements().All(e => e.Name.Namespace == XNamespace.None && !e.HasAttributes
                    && (e.Name == "bonus" || fields.Contains(e.Name.LocalName) && !e.HasElements
                        || e.Name == "allowmultiple" && !e.HasElements && string.IsNullOrWhiteSpace(e.Value))),
                "lifestyle-quality-source-mechanic-unconsumed", path);
            BindSelectedLifestyleQuality3775(qualitySource, option, authority, path);
            owners.Add(new Owner("LifestyleQuality", qualityId, qualitySourceId, quality, qualitySource, 1, selection.Extra, true, path));
        }
        Need(remaining.Count == 0, "legacy-lifestyle-generated-child-missing", path);
        owners.Add(new Owner("Lifestyle", id, sourceId, saved, source, 1, "", true, path));
        return true;
    }

    private static void CompareLegacyLifestyleFields10800(XElement saved, XElement native, string path, bool quality, bool legacyGrid)
    {
        Need(!saved.HasAttributes && saved.Nodes().All(n => n is XElement || n is XText t && string.IsNullOrWhiteSpace(t.Value)),
            "lifestyle-saved-source-mismatch", path);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in saved.Elements())
        {
            string name = field.Name.LocalName;
            _ = Node(saved, name); // Reject duplicate/namespaced fields, including passive data.
            Need(!field.HasAttributes, "lifestyle-saved-source-mismatch", path + "/" + name);
            if (!quality && name is "lifestylequalities" or "freegrids") { present.Add(name); continue; }
            if (name is "notes" or "notesColor" or "customname" or "sortorder" or "print")
            { Need(!field.HasElements, "lifestyle-saved-source-mismatch", path); continue; }
            if (!quality && name == "primarytenant") { _ = Flag(saved, name); continue; }
            if (quality && name == "bonus")
            { Need(!field.HasElements && string.IsNullOrWhiteSpace(field.Value), "lifestyle-saved-bonus-unconsumed", path); continue; }
            string target = name switch { "costforearea" when !quality => "costforarea", "id" when quality => "sourceid",
                "contributetolimit" when quality => "uselpcost", _ => name };
            var expected = Node(native, target);
            Need(expected is not null && !field.HasElements, "lifestyle-saved-field-unconsumed", path + "/" + name);
            if (!quality && target == "splitcostwithroommates")
            { Need(Int(saved, "roommates", 0) == 0 || Flag(saved, name) == Flag(native, target), "lifestyle-saved-source-mismatch", path); }
            else if (!quality && target is "basearea" or "basecomforts" or "basesecurity" && Node(saved, "maxarea") is null)
            {
                // Desktop reloads all three bases/maxima from enabled tables when
                // maxarea is absent. Only the historical zero cache or exact source value is admitted.
                Need(Int(saved, name) == 0 || field.Value == expected!.Value, "lifestyle-saved-source-mismatch", path);
            }
            else if (quality && legacyGrid && target == "lifestylequalitysource")
                Need(field.Value is "Selected" or "BuiltIn", "legacy-lifestyle-grid-origin", path);
            else if (quality && legacyGrid && target is "free" or "isfreegrid")
                Need(Flag(saved, name) == Flag(native, target), "legacy-lifestyle-grid-flag", path);
            else if (quality && target == "allowed")
            {
                var names = field.Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
                Need(names.Length == names.Distinct(StringComparer.Ordinal).Count()
                    && names.Order(StringComparer.Ordinal).SequenceEqual(expected!.Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal)),
                    "lifestyle-saved-source-mismatch", path + "/allowed");
            }
            else Need(field.Value == expected!.Value, "lifestyle-saved-source-mismatch", path + "/" + name);
            if (present.Contains(target)) Need(field.Value == Node(saved, target)?.Value, "legacy-lifestyle-conflicting-alias", path);
            present.Add(target);
        }
        foreach (var expected in native.Elements())
        {
            string name = expected.Name.LocalName;
            if (present.Contains(name)) continue;
            bool allowed = !quality ? name is "lp" or "maxarea" or "maxcomforts" or "maxsecurity" or "splitcostwithroommates"
                    || name is "city" or "district" or "borough" && expected.Value == ""
                : name is "area" or "comforts" or "security" or "areamaximum" or "comfortsmaximum" or "securitymaximum"
                    || name == "print" || name == "free" && (legacyGrid || expected.Value == "False")
                    || name == "isfreegrid" && legacyGrid;
            Need(allowed, "legacy-lifestyle-missing-field", path + "/" + name);
        }
    }
}
