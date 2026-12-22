using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private const string NativeLifestyleQuality4017 = "6c47713d-46ba-495d-800c-f77c306cf9df";
    private const string NativeSettingsDigest4017 = "sha256:785b5b3a3a9f34643d60c6f1ebb3125e57235d80d724f18034237ad5131a2307";
    private const string NativeLifestylesDigest4017 = "sha256:a850a75f67868c50204f3c20ab695d844090a252c6d93cfe22b4034604d842b1";
    private static readonly AsyncLocal<NativeLifestyleTrace4017?> ActiveNativeLifestyleTrace4017 = new();

    private sealed record NativeLifestyleMerge4017(XElement Root, CharacterCreationPolicySource Rules,
        CharacterCreationPolicySource Amendment, string ExecutionDigest);

    private sealed partial class RuleSourceAccounting
    {
        private sealed record NativeLifestyleReceipt4017(string InvocationDigest, string ExecutionDigest,
            CharacterCreationPolicySource Rules, CharacterCreationPolicySource Amendment,
            string InventoryDigest);
        private readonly ConditionalWeakTable<CharacterCreationRuleSourceScopeInvocation,
            NativeLifestyleReceipt4017> nativeLifestyleReceipts4017 = new();

        private bool CanExecuteNativeLifestyle4017(CharacterCreationRuleSourceScopeInvocation invocation)
            => nativeLifestyleCompleteRequest4018 is not null
                && invocation.RequestDigest == nativeLifestyleCompleteRequest4018
                && CapturePurchases && captureCompleteSkillCaps && !UsePrePurchaseInputs
                && !CurrentSourceSemantics && currentEnvironmentProfile is null
                && resolver._creationSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                && HasNativeLifestyleInputs4045 && inputs.ProfileId == NativeSr5CreationProfiles.Priority
                && inputs.SelectionInputs.Count == 1 && invocation.CaptureDigest == captureDigest
                && invocation.SourceExecution832 && invocation.LifestyleAuthority718 is not null
                && invocation.Lifestyles718 is not null
                && invocation.TryGetCompletedConsumer("lifestyles", out _);

        // A merged tree alone grants nothing. Application supplies the original
        // completed Rules report, authenticated by this exact retained executor.
        public override string? ExecuteNativeLifestyleAmendment4016(
            CharacterCreationRuleSourceScopeInvocation invocation, CharacterCreationRuleSourceScopeResult report,
            CharacterCreationPolicySource source)
        {
            if (!CanExecuteNativeLifestyle4017(invocation) || !report.IsComplete
                || !HasExecutedSourceScope955(invocation, report)
                || !nativeLifestyleReceipts4017.TryGetValue(invocation, out var receipt)
                || receipt.InvocationDigest != NativeLifestyleInvocationDigest4017(invocation)
                || source != receipt.Amendment || report.Scope != "lifestyles"
                || report.ObligationId != $"source:{receipt.Rules.Kind}:{receipt.Rules.Order}"
                || report.SourceDigest != receipt.Rules.ContentDigest
                || !invocation.TryGetCompletedConsumer("lifestyles", out var consumer)
                || report.ConsumerDigest != consumer
                || receipt.InventoryDigest != NativeLifestyleInventoryDigest4017(report.Operations)
                || !executedScopes955.TryGetValue(invocation, out var reports)
                || !reports.TryGetValue(report, out var executed)
                || executed.ScopeDigest != SourceScopeExecutionDigest955(invocation, report)) return null;
            try
            {
                if (report.Operations[0].Disposition != CharacterCreationSourceOperationDisposition.Structural
                    || report.Operations[0].OperationResult718 is not { } rootResult) return null;
                using var result = JsonDocument.Parse(rootResult);
                if (result.RootElement.ValueKind != JsonValueKind.Object
                    || !result.RootElement.TryGetProperty("NativeLifestyleMerge4017", out var merged)
                    || merged.ValueKind != JsonValueKind.String
                    || merged.GetString() != receipt.ExecutionDigest) return null;
                // Recreate the resolver, selection, inventory and real merge again
                // at consumption time. A stale or caller-resealed report cannot
                // turn an earlier observation into selected-source execution.
                if (!TryReplayNativeLifestyle4017(invocation, out var replay)
                    || replay!.ExecutionDigest != receipt.ExecutionDigest
                    || replay.Rules != receipt.Rules || replay.Amendment != receipt.Amendment
                    || receipt.InvocationDigest != NativeLifestyleInvocationDigest4017(invocation)
                    || !HasExecutedSourceScope955(invocation, report)) return null;
                return CharacterCreationFinalizationDigest.Compute(new
                {
                    Operation = "native-priority-lifestyle-amendment-execution4017",
                    receipt.InvocationDigest, receipt.ExecutionDigest, receipt.InventoryDigest,
                    Rules = receipt.Rules, Amendment = receipt.Amendment, executed.ScopeDigest
                });
            }
            catch (Exception error) when (NativeLifestyleRejection4017(error)) { return null; }
        }

        internal bool TryExecuteNativeLifestyleMerge4017(SourceDataContext context,
            CharacterCreationRuleSourceScopeInvocation invocation, out XElement? root, out string? digest)
        {
            root = null;
            digest = null;
            nativeLifestyleReceipts4017.Remove(invocation);
            if (!CanExecuteNativeLifestyle4017(invocation)
                || !ReferenceEquals(context.SourceInputs.Accounting, this)
                || !context.SourceInputs.HasImmutableRetainedInputs7956) return false;
            try
            {
                string invocationDigest = NativeLifestyleInvocationDigest4017(invocation);
                if (!context.TryObserveNativeLifestyleMerge4017(inputs, invocation, out var observed)
                    || !TryReplayNativeLifestyle4017(invocation, out var replay)
                    || observed!.ExecutionDigest != replay!.ExecutionDigest
                    || observed.Rules != replay.Rules || observed.Amendment != replay.Amendment
                    || !XNode.DeepEquals(observed.Root, replay.Root)
                    || context.SourceInputs.HasSourceDrift
                    || invocationDigest != NativeLifestyleInvocationDigest4017(invocation)
                    || !invocation.TryGetCompletedConsumer("lifestyles", out var consumer)) return false;

                var inventory = new SourceScopeLedger(observed.Root, invocation, consumer,
                    $"source:{observed.Rules.Kind}:{observed.Rules.Order}");
                nativeLifestyleReceipts4017.Add(invocation, new(invocationDigest, observed.ExecutionDigest,
                    observed.Rules, observed.Amendment, NativeLifestyleInventoryDigest4017(inventory.Operations)));
                root = observed.Root;
                // The consumer binds this execution into its root operation.
                // Its report still uses the original Rules source identity.
                digest = observed.ExecutionDigest;
                return true;
            }
            catch (Exception error) when (NativeLifestyleRejection4017(error)) { return false; }
        }

        private bool TryReplayNativeLifestyle4017(CharacterCreationRuleSourceScopeInvocation invocation,
            out NativeLifestyleMerge4017? replay)
        {
            replay = null;
            if (nativeLifestyleCompleteRequest4018 is null || invocation.RequestDigest != nativeLifestyleCompleteRequest4018
                || !HasNativeLifestyleInputs4045) return false;
            var fresh = new RuleSourceAccounting(inputs, captureDigest, sourcebooks800: sourcebookSelection800,
                sourceExecutionSchema: CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4,
                nativeProjection4045: nativeSourcebookProjection4045);
            if (!fresh.EnablePurchaseSourceExecution() || !fresh.EnableCompleteSkillCapSourceExecution()) return false;
            // Carry only this executor's prior Complete opt-in and validated
            // projection. Replaying a merge must not manufacture a request.
            fresh.nativeLifestyleCompleteRequest4018 = nativeLifestyleCompleteRequest4018;
            if (resolver._sourcebooks800 && !fresh.EnableCandidateSourcebookSelection()) return false;
            using var operation = fresh.resolver.CreateOperationScope();
            return operation.TryCreateContext(inputs.CharacterXml) is SourceDataContext context
                && context.TryObserveNativeLifestyleMerge4017(inputs, invocation, out replay)
                && !context.SourceInputs.HasSourceDrift;
        }

        private static string NativeLifestyleInventoryDigest4017(IReadOnlyList<CharacterCreationSourceOperation> operations)
            => CharacterCreationFinalizationDigest.Compute(operations.Select(row => new
                { row.Order, row.Path, row.SourceDigest }).ToArray());

        private static string NativeLifestyleInvocationDigest4017(CharacterCreationRuleSourceScopeInvocation invocation)
            => CharacterCreationFinalizationDigest.Compute(new
            {
                invocation.PolicyDigest, invocation.CaptureDigest, invocation.RequestDigest, invocation.GraphDigest,
                invocation.SourceExecution832, invocation.WorkspaceId718, invocation.StartingLifestyleId718,
                invocation.LifestyleAuthority718, invocation.Lifestyles718,
                Consumer = invocation.TryGetCompletedConsumer("lifestyles", out var consumer) ? consumer : null
            });
    }

    private sealed partial class SourceDataContext
    {
        // CreationSources718 must use this root to construct its ledger BEFORE
        // ExecuteLifestyle718. A false result must leave the amendment unconsumed.
        internal bool TryExecuteNativeLifestyleMerge4017(CharacterCreationRuleSourceScopeInvocation invocation,
            out XElement? root, out string? digest)
        {
            root = null;
            digest = null;
            return _sourceInputs.Accounting is { } accounting
                && accounting.TryExecuteNativeLifestyleMerge4017(this, invocation, out root, out digest);
        }

        internal bool TryObserveNativeLifestyleMerge4017(RetainedCharacterRuleSourceInputs retained,
            CharacterCreationRuleSourceScopeInvocation invocation, out NativeLifestyleMerge4017? observed)
        {
            observed = null;
            using var read = _sourceInputs.Enter();
            if (!_sourceInputs.HasImmutableRetainedInputs7956 || _sourceInputs.HasSourceDrift
                || _sourceInputs.CreationSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || _sourceInputs.Accounting is not { CapturePurchases: true, CurrentSourceSemantics: false,
                    UsePrePurchaseInputs: false } accounting
                || !accounting.HasRetainedNativeLifestyle4018(this) || !MatchesRetainedSelection(retained)
                || _settingsProfileId != NativeSr5CreationProfiles.Priority || SettingsFile != NativeSr5CreationProfiles.SettingsFile
                || _buildMethod != CharacterCreationBuildMethods.Priority || !HasLifestyleMechanics2684
                || _customDirectories.Count != 1 || _catalog.Overlays.Any(pack => pack.Enabled)
                || !TryResolveCreationEffectivePolicy(out var policy) || policy is null
                || policy.PolicyDigest != retained.PolicyDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var profile)
                || profile is null || !TryResolveCreationPrerequisiteAuthority(out var authority)
                || accounting.ExecuteNativeProfileSelection4011(this, profile, authority, invocation) is not { } selection)
                return false;

            var amendments = policy.Sources.Where(source => source.Kind != CharacterCreationPolicySourceKind.Rules).ToArray();
            var rules = policy.Sources.Where(source => source.Kind == CharacterCreationPolicySourceKind.Rules
                && source.SourceId == "lifestyles").ToArray();
            if (amendments is not [var amendment] || amendment.Kind != CharacterCreationPolicySourceKind.SelectedAmend
                || amendment.Order != 0 || amendment.SourceId != "amend"
                || !CharacterCreationFinalizationDigest.IsCanonical(amendment.ContentDigest)
                || rules is not [var rule] || !CharacterCreationFinalizationDigest.IsCanonical(rule.ContentDigest)) return false;

            // This successor is deliberately only the stock native Priority
            // profile and stock lifestyle catalogue at this implementation's base.
            // Both are read through retained custody, never the host filesystem.
            var settingsBytes = _sourceInputs.DescribeCurrentCatalogFragment7644(Path.Combine(_catalog.BaseDataPath, SettingsFile));
            var lifestyleBytes = _sourceInputs.DescribeCurrentCatalogFragment7644(Path.Combine(_catalog.BaseDataPath, "lifestyles.xml"));
            if (settingsBytes.Digest != NativeSettingsDigest4017
                || lifestyleBytes.Digest != NativeLifestylesDigest4017) return false;

            var directory = _customDirectories[0];
            // The profile selector above re-executed manifest GUID/version
            // binding and the existing exact byte validator. Retain the complete
            // recursive inventory here too; non-XML or nested extras are fatal.
            var files = EnumerateSourceFiles(directory.Path, "*", SearchOption.AllDirectories)
                .OrderBy(path => Path.GetRelativePath(directory.Path, path), StringComparer.Ordinal).ToArray();
            if (!files.Select(path => Path.GetRelativePath(directory.Path, path).Replace('\\', '/'))
                .SequenceEqual(new[] { "amend_lifestyles.xml", "manifest.xml" }, StringComparer.Ordinal)) return false;
            var inventory = files.Select(path =>
            {
                var fragment = _sourceInputs.DescribeCurrentCatalogFragment7644(path);
                return new { File = Path.GetFileName(path), fragment.Identity, fragment.Digest };
            }).ToArray();
            if (!TryLoadXml(files[0], out var package) || package?.Root is not { } packageRoot
                || !TryLoadEffectiveDocument(_catalog, "lifestyles.xml", out var document)
                || document?.Root is not { } stock || !CreationEnvelope718(stock, "lifestyles")
                || stock.Elements("qualities").Elements("quality")
                    .Where(row => ReadValue(row, "id") == NativeLifestyleQuality4017).ToArray() is not [var original]) return false;

            var trace = new NativeLifestyleTrace4017(_sourceInputs);
            XElement? actual;
            var previous = ActiveNativeLifestyleTrace4017.Value;
            try
            {
                if (previous is not null) return false;
                ActiveNativeLifestyleTrace4017.Value = trace;
                if (!TryResolveTarget("lifestyles.xml", ["qualities"], "quality", NativeLifestyleQuality4017,
                        string.Empty, out actual) || actual is null) return false;
            }
            finally { ActiveNativeLifestyleTrace4017.Value = previous; }
            if (!trace.Verify(packageRoot, original, actual)) return false;

            // Preserve all containers, metadata, rows and their order. Only the
            // single production-resolved row replaces its original stock row.
            var stitched = new XElement(stock);
            stitched.Element("qualities")!.Elements("quality")
                .Single(row => ReadValue(row, "id") == NativeLifestyleQuality4017).ReplaceWith(new XElement(actual));
            foreach (var group in new[] { ("lifestyles", "lifestyle"), ("qualities", "quality"),
                ("comforts", "comfort"), ("neighborhoods", "neighborhood"), ("securities", "security") })
            {
                if (!TryEnumerateTargets("lifestyles.xml", [group.Item1], group.Item2, out var resolved)
                    || !stitched.Element(group.Item1)!.Elements().Select(Xml4017).Order(StringComparer.Ordinal)
                        .SequenceEqual(resolved.Select(Xml4017).Order(StringComparer.Ordinal), StringComparer.Ordinal)) return false;
            }
            if (_sourceInputs.HasSourceDrift || !CreationEnvelope718(stitched, "lifestyles")) return false;
            observed = new(stitched, rule, amendment, CharacterCreationFinalizationDigest.Compute(new
            {
                Operation = "resolve-native-priority-lifestyle-merge4017", invocation.CaptureDigest,
                RawPolicyDigest = retained.PolicyDigest, Selection = selection,
                Settings = settingsBytes.Digest, Stock = lifestyleBytes.Digest,
                ManifestId = directory.ManifestId, Version = string.Join('.', directory.Version.Parts),
                Inventory = inventory, Rules = rule, Amendment = amendment, Operations = trace.Operations,
                EffectiveXml = Xml4017(stitched)
            }));
            return true;
        }
    }

    private sealed class NativeLifestyleTrace4017(SourceInputSnapshot inputs)
    {
        internal sealed record Operation(string Kind, string Selector, int Matches, string Before, string After);
        internal readonly List<Operation> Operations = [];

        internal IDisposable? Observe(XElement parent, XElement amendment, string operation, int matches)
        {
            // The ordinary id leaf is an identity selector, not one of the five
            // explicitly declared mutations. Final row equality still binds it.
            if (amendment.Attribute("amendoperation") is null) return null;
            if (!ReferenceEquals(inputs, ActiveSourceInputs.Value) || Operations.Count >= 5)
                throw RetainedCharacterRuleSourceInputs.Rejected();
            int index = Operations.Count;
            Operations.Add(new(operation, Xml4017(amendment), matches, Xml4017(parent), string.Empty));
            return new Observation(() => Operations[index] = Operations[index] with { After = Xml4017(parent) });
        }

        internal bool Verify(XElement package, XElement before, XElement actual)
        {
            var declarations = package.Elements("qualities").Elements("quality").ToArray();
            if (declarations is not [var declaration] || ReadValue(declaration, "id") != NativeLifestyleQuality4017
                || Operations.Count != 5) return false;
            var nodes = declaration.Elements().Where(node => node.Name != "id").ToArray();
            string[] names = ["comfortsminimum", "securityminimum", "comfortsmaximum", "securitymaximum", "required"];
            string[] kinds = ["REMOVE", "REMOVE", "REPLACE", "REPLACE", "APPEND"];
            int[] matches = [1, 1, 0, 0, 1];
            if (nodes.Length != 5 || !nodes.Select(node => node.Name.ToString()).SequenceEqual(names)) return false;
            var replay = new XElement(before);
            for (int i = 0; i < nodes.Length; i++)
            {
                var operation = Operations[i];
                if (operation.Kind != kinds[i] || operation.Matches != matches[i]
                    || operation.Selector != Xml4017(nodes[i]) || operation.Before != Xml4017(replay)
                    || !TryApplyAmendmentNode(replay, nodes[i]) || operation.After != Xml4017(replay)) return false;
            }
            return XNode.DeepEquals(replay, actual);
        }

        private sealed class Observation(Action finish) : IDisposable
        {
            public void Dispose() => finish();
        }
    }

    private static string Xml4017(XElement element) => element.ToString(SaveOptions.DisableFormatting);
    private static bool NativeLifestyleRejection4017(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or ArgumentException or OverflowException or FormatException or System.Xml.XmlException or JsonException;
}
