using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Runs the unchanged Task003 assertion over every checkpoint in a captured native publication run.</summary>
/// <remarks>2026-12-04: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229. The accepted Phase 0 captures and original literals retain the publication and recovery assertions while later phases implement the production publication service. Expected commit IDs for independently created sender commits are pinned to each retained fixture.</remarks>
public sealed partial class DoltCommitBoundaryTests
{
    private const string OldSchema = "C8D61E706F0D2753339839D037CA808FFB2B7F6D0840FA35C5E3FD034268A2EB";
    private const string NewSchema = "F93D69535322596AC1A701D29BF31124B00BCC131DB117B155A2330F3BB47800";
    private static readonly Guid RequestId = Guid.Parse("19533c65-c792-4f2b-9970-9c18e7e76cab");
    private static readonly Guid NodeId = Guid.Parse("a129208d-3fb4-43ee-987b-a09bc673643a");
    private static readonly Guid ProjectId = Guid.Parse("e16f1602-07df-4438-9e20-3495a8262ef1");
    private static readonly Guid Epoch = Guid.Parse("6aaa06b7-1862-4858-8f38-92d8a8a71deb");
    private const string ReceiptId = "35c913bc-4e24-4692-8837-284630272305";

    /// <summary>Checks the physically reconciled result and the physically lossy refusal with one oracle.</summary>
    /// <param name="reconciled">Selects the positive or the stored-field refusal capture.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativePublicationSatisfiesFrozenSharedContract(bool reconciled)
    {
        var scenario = reconciled ? "Reconciled" : "StoredFieldLoss";
        using var document = OpenPublicationCapture(scenario);
        var native = document.RootElement;
        Assert.Equal(scenario, native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());
        var expected = FrozenExpectation(reconciled);
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new NativePublicationProbe(native), expected);
    }

    /// <summary>Checks a real competing head advance between compatibility preflight and the guarded recheck.</summary>
    [Fact]
    public void StalePhysicalHeadRequiresCanonicalRejection()
    {
        using var document = OpenPublicationCapture("StaleHeadConflict");
        var native = document.RootElement;
        Assert.Equal("StaleHeadConflict", native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var prepared = Assert.Single(events, item => item.GetProperty("kind").GetString() == "competing-prepared");
        var competing = prepared.GetProperty("head").GetString()!;
        var oldTarget = FrozenExpectation(true).BeforeStorage.Target;
        Assert.Equal(oldTarget.Head, Assert.Single(prepared.GetProperty("parents").EnumerateArray()).GetString());
        Assert.NotEqual(oldTarget.Head, competing);
        var race = Assert.Single(events, item => item.GetProperty("kind").GetString() == "competing-fixture-advance");
        Assert.Equal(oldTarget.Head, race.GetProperty("oldHead").GetString());
        Assert.Equal(competing, race.GetProperty("newHead").GetString());
        Assert.Equal("ff-only", race.GetProperty("nativeMode").GetString());
        Assert.True(race.GetProperty("fenceHeld").GetBoolean());
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new NativePublicationProbe(native), FrozenStaleExpectation(competing));
    }

    /// <summary>Checks the actual same-head schema race and refusal with the shared publication oracle.</summary>
    [Fact]
    public void StalePhysicalSchemaAtSameHeadRequiresCanonicalRefusal()
    {
        using var document = OpenPublicationCapture("StaleSchemaConstraint");
        var native = document.RootElement;
        Assert.Equal("StaleSchemaConstraint", native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var initial = FrozenExpectation(true);
        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var revisedTarget = AssertWorkingTitleSchemaRace(events, initial.BeforeStorage.Target);
        var actualConstraint = Assert.Single(events, item => item.GetProperty("kind").GetString() == "native-constraint-control");
        Assert.Equal(1, actualConstraint.GetProperty("exit").GetInt32());
        Assert.Contains("string 'published' is too large for column 'title'", actualConstraint.GetProperty("stderr").GetString());

        var storage = initial.AtApplyStorage with { Target = revisedTarget };
        var expectation = initial with
        {
            After = initial.AtApply, AtApplyStorage = storage, AfterStorage = storage,
            Reply = new("Http", 409, "incompatible_schema", null, "None", false),
            Admission = [.. initial.Admission.Take(3), new("Verify", "constraint",
                new(initial.Candidate.Head, revisedTarget, "constraint", null))]
        };
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new NativePublicationProbe(native), expectation);
    }

    /// <summary>Checks that missing compatibility measurements leave the native publication state intact.</summary>
    /// <remarks>2026-12-04, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008,
    /// TEST-MCP-229. Checks initial absence and absence on recheck after independently measured working DDL.</remarks>
    /// <param name="scenario">Selects the native initial or post-fence absence capture.</param>
    [Theory]
    [InlineData("Missing")]
    [InlineData("StaleSchemaMissing")]
    public void MissingNativeCompatibilityRequiresCanonicalRefusal(string scenario)
    {
        using var document = OpenPublicationCapture(scenario);
        var native = document.RootElement;
        Assert.Equal(scenario, native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var initial = FrozenExpectation(true);
        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var withheld = Assert.Single(events, item => item.GetProperty("kind").GetString() == "compatibility-evidence-unavailable");
        var revised = scenario == "StaleSchemaMissing";
        var target = revised ? AssertWorkingTitleSchemaRace(events, initial.BeforeStorage.Target) : initial.BeforeStorage.Target;
        Assert.Equal(revised ? "after-working-ddl" : "preflight", withheld.GetProperty("at").GetString());
        if (revised)
        {
            Assert.Equal(target.Head, withheld.GetProperty("target").GetString());
            Assert.Equal(target.SchemaFingerprint, withheld.GetProperty("fingerprint").GetString());
        }

        var missing = new Phase0PublicationAdmissionEvent("Verify", "missing",
            new(initial.Candidate.Head, target, "missing", null));
        var admission = revised
            ? new[] { initial.Admission[0], initial.Admission[1], initial.Admission[2], missing }
            : new[] { initial.Admission[0], missing, initial.Admission[2] };
        var storage = initial.AtApplyStorage with { Target = target };
        var expectation = initial with
        {
            After = initial.AtApply, AtApplyStorage = storage, AfterStorage = storage,
            Reply = new("Http", 409, "incompatible_schema", null, "None", false),
            Admission = admission
        };
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new NativePublicationProbe(native), expectation);
    }

    /// <summary>Verifies a fenced schema revision at the original commit without changing working or committed values.</summary>
    /// <remarks>2026-12-04, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008,
    /// TEST-MCP-229. Shares the independent native DDL assertion for constraint and stale-evidence refusals.</remarks>
    /// <param name="events">Native fixture events including the independent before and after store reads.</param>
    /// <param name="previousTarget">The frozen original target reference and schema.</param>
    /// <returns>The independently pinned revised target.</returns>
    private static Phase0PublicationSchemaTarget AssertWorkingTitleSchemaRace(
        JsonElement[] events, Phase0PublicationSchemaTarget previousTarget)
    {
        var revisedTarget = previousTarget with
        {
            SchemaFingerprint = "779E5BBF8382BF0089F2FE7AF990937BFF13CA9091490E1E82E2FB28A268CE1C"
        };
        var race = Assert.Single(events, item => item.GetProperty("kind").GetString() == "working-schema-race");
        var before = race.GetProperty("before");
        var after = race.GetProperty("after");
        Assert.Equal(40, race.GetProperty("titleWidthBefore").GetInt32());
        Assert.Equal(8, race.GetProperty("titleWidthAfter").GetInt32());
        Assert.True(race.GetProperty("fenceHeld").GetBoolean());
        Assert.True(race.GetProperty("committedSchemaUnchanged").GetBoolean());
        Assert.Equal(previousTarget.Head, before.GetProperty("head").GetString());
        Assert.Equal(previousTarget.Head, after.GetProperty("head").GetString());
        Assert.Equal(previousTarget.SchemaFingerprint, before.GetProperty("fingerprint").GetString());
        Assert.Equal(revisedTarget.SchemaFingerprint, after.GetProperty("fingerprint").GetString());
        Assert.Equal(before.GetProperty("committed").GetString(), after.GetProperty("committed").GetString());
        Assert.Equal(before.GetProperty("working").GetString(), after.GetProperty("working").GetString());
        return revisedTarget;
    }

    /// <summary>Checks an equivalent fenced recheck after the schema of an actual referenced table changed.</summary>
    /// <remarks>2026-12-04, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TR-MCP-FEDERATION-008,
    /// TEST-MCP-229. Applies the shared oracle to the independent native mixed-version ancestry, rows and receipt.</remarks>
    [Fact]
    public void StaleCompatibleNativeSchemaPreservesNormalPublication()
    {
        using var document = OpenPublicationCapture("StaleSchemaCompatible");
        var native = document.RootElement;
        Assert.Equal("StaleSchemaCompatible", native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var initial = FrozenExpectation(true, new(
            "ch4kcjqnj7tud7j0f9gmeekug7crulvq", "50hnbvbhjaika1u56q4gl6m2073ll39u",
            "rj15pbk29fciprik1ab43gs8ateanvli", "s25jb4jfkamj34kq6h8gsonfapcj7iqf",
            "4ltprp0s99furg232tvri3cqcpf9i522", "A97F09D08FC671FDB3135682B70701CFFC75F9F1B906923792A740D88CD8018F"));
        const string revisedFingerprint = "8D719E1859E024FF61C8CCF0814BFC2F3DADD6371CE5A67D6B15F1DBC142807C";
        var revised = initial.AtApplyStorage.Target with { SchemaFingerprint = revisedFingerprint };
        AssertReferencedSchemaRace(native, initial.BeforeStorage.Target, revised);

        var expectation = initial with
        {
            AtApplyStorage = initial.AtApplyStorage with { Target = revised },
            AfterStorage = initial.AfterStorage with
            {
                Target = initial.AfterStorage.Target with { SchemaFingerprint = revisedFingerprint }
            },
            Admission = [.. initial.Admission.Take(3), new("Verify", "equivalent",
                new(initial.Candidate.Head, revised, "equivalent", initial.AfterStorage.CommittedRows)),
                .. initial.Admission.Skip(3)]
        };
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new NativePublicationProbe(native), expectation);
    }

    /// <summary>Checks that the working revision changes the referenced schema while preserving data and the committed root.</summary>
    /// <remarks>2026-12-04, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync,
    /// TR-MCP-FEDERATION-008, TEST-MCP-229. The working parent constraint and keys persist after reopening.</remarks>
    /// <param name="native">The independently captured native events.</param>
    /// <param name="original">The target from the pinned sender input.</param>
    /// <param name="revised">The target with a compatible working revision.</param>
    private static void AssertReferencedSchemaRace(JsonElement native, Phase0PublicationSchemaTarget original,
        Phase0PublicationSchemaTarget revised)
    {
        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var race = Assert.Single(events, item => item.GetProperty("kind").GetString() == "referenced-schema-race");
        var before = race.GetProperty("before");
        var after = race.GetProperty("after");
        Assert.True(race.GetProperty("fenceHeld").GetBoolean());
        Assert.True(race.GetProperty("committedSchemaUnchanged").GetBoolean());
        Assert.Equal(original.Head, before.GetProperty("head").GetString());
        Assert.Equal(original.Head, after.GetProperty("head").GetString());
        Assert.Equal(original.SchemaFingerprint, before.GetProperty("fingerprint").GetString());
        Assert.Equal(revised.SchemaFingerprint, after.GetProperty("fingerprint").GetString());
        Assert.Equal(before.GetProperty("committed").GetString(), after.GetProperty("committed").GetString());
        Assert.Equal(before.GetProperty("working").GetString(), after.GetProperty("working").GetString());
        Assert.Contains("fk_fixture_owner", before.GetProperty("schema").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("valid_owner", before.GetProperty("ownerDdl").GetString(), StringComparison.Ordinal);
        var revisedDdl = after.GetProperty("ownerDdl").GetString();
        Assert.Contains("CONSTRAINT `valid_owner` CHECK ((`id` > 0))", revisedDdl, StringComparison.Ordinal);
        foreach (var checkpoint in new[] { "Attempted", "Reopened", "Retried" })
        {
            var state = Assert.Single(events, item => item.TryGetProperty("name", out var name) &&
                name.GetString() == checkpoint).GetProperty("public");
            Assert.Equal(revisedDdl, state.GetProperty("ownerDdl").GetString());
            var keys = state.GetProperty("ownerKeys").GetString();
            Assert.NotNull(keys);
            Assert.Equal(["id", "1", "2"], keys.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        }
    }

    /// <summary>Checks guarded rejection of a physically changed persisted default after sender reconciliation.</summary>
    [Fact]
    public void NativeChangedDefaultRequiresCanonicalRefusal()
    {
        const string raw = "4hkl3nm8gdu1j6f2tlh7aa0h1bm0ul84";
        const string targetHead = "vr0rvmpnifhon9b2darrr0h3vpip59iu";
        var staged = OperatingSystem.IsWindows() ? "7abdvp1lokd3mb3su15m2iglavd47pej" : "helcark762ulu6367475mkokds88bmhk";
        using var document = OpenPublicationCapture("PhysicalChangedDefault");
        var native = document.RootElement;
        Assert.Equal("PhysicalChangedDefault", native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var prepared = Assert.Single(events, item => item.GetProperty("kind").GetString() == "sender-native-projection");
        Assert.Equal("3177EF0B36F3D58F66D67746FEC52E5097ADA7342DB7F3440A809EB6538257F5",
            prepared.GetProperty("independentOperandsSha256").GetString());
        Assert.Equal("BB640F8D5BB12C4279E2BA34278985C77EABB6DED7A2ACC2609C630965DD9DEF",
            prepared.GetProperty("independentOperandSourceSha256").GetString());
        Assert.Equal(raw, prepared.GetProperty("source").GetProperty("head").GetString());
        Assert.Equal(targetHead, prepared.GetProperty("preexistingTarget").GetProperty("head").GetString());
        Assert.Equal(staged, prepared.GetProperty("result").GetProperty("head").GetString());
        Assert.Equal(new[] { raw, targetHead }, prepared.GetProperty("parents").EnumerateArray().Select(parent => parent.GetString()));

        var candidateUpload = Assert.Single(events, item => item.GetProperty("kind").GetString() == "staged-native-read");
        Assert.Equal(staged, candidateUpload.GetProperty("read").GetProperty("head").GetString());
        Assert.Contains("3,1,new row,3.750,9", candidateUpload.GetProperty("read").GetProperty("committed").GetString());
        Assert.All(events.Where(item => item.GetProperty("kind").GetString() == "state"), state =>
            Assert.Empty(state.GetProperty("durable").GetProperty("intents").EnumerateArray()));

        var reference = FrozenExpectation(false);
        var request = reference.Request with { CandidateHead = staged, ExpectedPublishedHead = targetHead };
        var target = new Phase0PublicationSchemaTarget(targetHead, 1, "9D4CCA7F5DA9E603CCCB65F2C2DB52BC83D983A61FBA6051C19BAB323F323EF2");
        var rows = reference.BeforeStorage.CommittedRows;
        var intended = new Phase0PublicationStoredRow(3, 1, "new row", 3.75m, 7, false, null);
        var candidate = new Phase0PublicationCandidate(raw, 1,
            [new(3, "Insert", ["Id", "ParentId", "Title", "Amount"])], [.. rows, intended]);
        const string common = "aq54onf4epi36n0f6dtm48qkvdnp3gbe";
        var before = reference.Before with
        {
            SourceHead = raw, SourceHistory = [.. reference.Before.PublicHistory, new(raw, [common])],
            HubHead = targetHead, PublicRefs = Refs(targetHead, targetHead, targetHead),
            PublicHistory = [.. reference.Before.PublicHistory, new(targetHead, [common])],
            Intent = request
        };
        var refusal = before with { UploadHead = staged, RecoveryRoots = [staged] };
        var storage = new Phase0PublicationStoredState(target, rows, rows);
        var observations = new Phase0PublicationAdmissionEvent[]
        {
            new("Authorization", "allowed"),
            new("Verify", "persisted_default", new(raw, target, "persisted_default", [.. rows, intended with { StoredRank = 9 }])),
            new("Fence", "allowed")
        };
        var probe = new NativePublicationProbe(native);
        var sent = events.Where(item => item.GetProperty("kind").GetString() == "request-sent").ToArray();
        var responses = events.Where(item => item.GetProperty("kind").GetString() == "request").ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal(sent.Length, responses.Length);
        foreach (var (wire, reply) in sent.Zip(responses))
        {
            Assert.Equal(request, probe.ReadRequest(wire.GetProperty("tuple")));
            Assert.Equal(wire.GetProperty("publisherPid").GetInt32(), reply.GetProperty("publisherPid").GetInt32());
            Assert.Equal(wire.GetProperty("clientPid").GetInt32(), reply.GetProperty("clientPid").GetInt32());
        }
        Phase0RemotePublicationContract.AssertMixedVersionPublication(probe,
            new(request, candidate, before, refusal, refusal, storage, storage, storage, reference.Reply, observations));
    }

    /// <summary>Confirms the real precision loss is refused before changing the protected native store.</summary>
    [Fact]
    public void NativeAlignedPrecisionLossRequiresCanonicalRefusal()
    {
        const string original = "ngj452vj3r85p2h89uf4g8oaomeinm3a";
        const string targetHead = "qpqnhlrt2ocntn2vf7tlr6okp7ug5v5a";
        var align = OperatingSystem.IsWindows() ? "qkl8reuqgc03m7rcbn0oqku44imedf7h" : "b188h58ok8auea39au73jn3tobhc7l4o";
        var staged = OperatingSystem.IsWindows() ? "qhldd15v5qiq27p3peaduldnb14itp7o" : "tho5qats2ls8m9qpdt6u0qupi64dp0aj";
        using var document = OpenPublicationCapture("PhysicalPrecisionLoss");
        var native = document.RootElement;
        Assert.Equal("PhysicalPrecisionLoss", native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var aligned = Assert.Single(events, item => item.GetProperty("kind").GetString() == "sender-native-precision-alignment");
        var originalRead = aligned.GetProperty("original");
        var alignedRead = aligned.GetProperty("read");
        Assert.Equal("UPDATE fixture SET amount=2.257 WHERE id=2", aligned.GetProperty("originalOperation").GetString());
        Assert.Equal(original, Assert.Single(aligned.GetProperty("parents").EnumerateArray()).GetString());
        var independentlyStaged = Assert.Single(events, item => item.GetProperty("kind").GetString() == "staged-native-read");
        var stagedRead = independentlyStaged.GetProperty("read");
        Assert.All(events.Where(item => item.GetProperty("kind").GetString() == "state"), state =>
            Assert.Empty(state.GetProperty("durable").GetProperty("intents").EnumerateArray()));

        const string root = "8vmdrnloagd2roorc5kbu9nf76maami5";
        const string common = "aq54onf4epi36n0f6dtm48qkvdnp3gbe";
        var reference = FrozenExpectation(false);
        var request = reference.Request with { CandidateHead = staged, ExpectedPublishedHead = targetHead };
        var target = new Phase0PublicationSchemaTarget(targetHead, 1, "C2AF3CA2E0127EA6B14D8CE9E0001E490796F8DD24D9C8F13CDC9751F1350B16");
        var rows = reference.BeforeStorage.CommittedRows;
        var sourceRows = new[] { rows[0], rows[1] with { Amount = 2.257m } };
        var narrowedRows = new[] { rows[0], rows[1] with { Amount = 2.26m } };
        var candidate = new Phase0PublicationCandidate(original, 1, [new(2, "Update", ["Amount"])], sourceRows);
        var before = reference.Before with
        {
            SourceHead = original, SourceHistory = [new(root, []), new(common, [root]), new(original, [common])],
            HubHead = targetHead, PublicRefs = Refs(targetHead, targetHead, targetHead),
            PublicHistory = [new(root, []), new(common, [root]), new(targetHead, [common])],
            Intent = request
        };
        var refusal = before with { UploadHead = staged, RecoveryRoots = [staged] };
        var storage = new Phase0PublicationStoredState(target, rows, rows);
        var admission = new Phase0PublicationAdmissionEvent[]
        {
            new("Authorization", "allowed"),
            new("Verify", "loss", new(original, target, "loss", narrowedRows)),
            new("Fence", "allowed")
        };
        var probe = new NativePublicationProbe(native);
        var sent = events.Where(item => item.GetProperty("kind").GetString() == "request-sent").ToArray();
        var replies = events.Where(item => item.GetProperty("kind").GetString() == "request").ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal(sent.Length, replies.Length);
        foreach (var (wire, reply) in sent.Zip(replies))
        {
            Assert.Equal(request, probe.ReadRequest(wire.GetProperty("tuple")));
            Assert.Equal(wire.GetProperty("publisherPid").GetInt32(), reply.GetProperty("publisherPid").GetInt32());
            Assert.Equal(wire.GetProperty("clientPid").GetInt32(), reply.GetProperty("clientPid").GetInt32());
        }
        var expected = new Phase0AlignedPublicationObservation(original, align, staged,
            [new(root, []), new(common, [root]), new(targetHead, [common]), new(original, [common]),
                new(align, [original]), new(staged, [align, targetHead])], sourceRows, narrowedRows, narrowedRows);
        var observed = new Phase0AlignedPublicationObservation(Head(originalRead), Head(alignedRead), Head(stagedRead),
            NativePublicationProbe.History(stagedRead.GetProperty("history").GetString()!),
            StoredRows(originalRead), StoredRows(alignedRead), StoredRows(stagedRead));
        Phase0RemotePublicationContract.AssertLossyAlignedPublication(probe,
            new(request, candidate, before, refusal, refusal, storage, storage, storage, reference.Reply, admission),
            expected, observed);

        static string Head(JsonElement read) => read.GetProperty("head").GetString()!;
        static Phase0PublicationStoredRow[] StoredRows(JsonElement read) =>
            NativePublicationProbe.Rows(read.GetProperty("committed").GetString()!);
    }

    /// <summary>Checks a real ordinary two-parent sender whose original compatibility cannot be verified.</summary>
    [Fact]
    public void NativeUnknownCompatibilityRequiresCanonicalRefusal()
    {
        const string linear = "21tj050qtbugtchrtb6ntado5ris2116";
        var peerEdit = OperatingSystem.IsWindows() ? "hf6406c9jnui4af1ml9e63b94m3gmt7o" : "br3cga60d01k2j8gigr4fggclvg4lvb3";
        var peer = OperatingSystem.IsWindows() ? "m5lhmkckc01rm0q2sqnglv7hrsm6ljsv" : "f835q0umis0qbfi9vaack6j876s72emu";
        var original = OperatingSystem.IsWindows() ? "doq8hqia65dbs6ccktdb5o1s6plek7ed" : "npbn0htr96mm3c41tlnpa0f0qjr5kbo7";
        var staged = OperatingSystem.IsWindows() ? "ft2req48lep05cb1foct6hm631ucj6sj" : "l10i2irpj80rhpbqib7jfoq4cg0dmm32";
        using var document = OpenPublicationCapture("Unknown");
        var native = document.RootElement;
        Assert.Equal("Unknown", native.GetProperty("case").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var events = native.GetProperty("events").EnumerateArray().ToArray();
        var incoming = Assert.Single(events, item => item.GetProperty("kind").GetString() == "ordinary-two-parent-source");
        var read = incoming.GetProperty("read");
        var linearRead = incoming.GetProperty("linearRead");
        var sourceParents = new[] { linear, peer }.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(original, read.GetProperty("head").GetString());
        Assert.Equal(linear, linearRead.GetProperty("head").GetString());
        Assert.Equal(sourceParents, incoming.GetProperty("parents").EnumerateArray().Select(parent => parent.GetString()));

        var expected = FrozenExpectation(true);
        var raw = expected.Candidate with { Head = original };
        Assert.Equal(raw.Rows, NativePublicationProbe.Rows(linearRead.GetProperty("committed").GetString()!));
        Assert.Equal(raw.Rows, NativePublicationProbe.Rows(read.GetProperty("committed").GetString()!));

        var target = expected.BeforeStorage.Target;
        var stage = Assert.Single(events, item => item.GetProperty("kind").GetString() == "staged-native-read");
        var stagedRead = stage.GetProperty("read");
        Assert.Equal(staged, stagedRead.GetProperty("head").GetString());
        Assert.Equal(target.SchemaFingerprint, stagedRead.GetProperty("fingerprint").GetString());
        Assert.Equal(new[] { target.Head, original }.Order(StringComparer.Ordinal),
            stage.GetProperty("parents").EnumerateArray().Select(parent => parent.GetString()));
        Assert.Equal(expected.AfterStorage.CommittedRows,
            NativePublicationProbe.Rows(stagedRead.GetProperty("committed").GetString()!));
        Assert.All(events.Where(item => item.GetProperty("kind").GetString() == "state"), state =>
            Assert.Empty(state.GetProperty("durable").GetProperty("intents").EnumerateArray()));

        const string common = "484ngnm68j8sdtp7g56a4ou9d1dl5mj9";
        var request = expected.Request with { CandidateHead = staged };
        var before = expected.Before with
        {
            SourceHead = original,
            SourceHistory = [.. expected.Before.SourceHistory, new(peerEdit, [common]), new(peer, [peerEdit]),
                new(original, sourceParents)],
            Intent = request
        };
        var unchanged = before with { UploadHead = staged, RecoveryRoots = [staged] };
        var observations = new Phase0PublicationAdmissionEvent[]
        {
            new("Authorization", "allowed"), new("Verify", "unknown", new(original, target, "unknown", null)),
            new("Fence", "allowed")
        };
        var probe = new NativePublicationProbe(native);
        var sent = events.Where(item => item.GetProperty("kind").GetString() == "request-sent").ToArray();
        var replies = events.Where(item => item.GetProperty("kind").GetString() == "request").ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal(sent.Length, replies.Length);
        foreach (var (wire, reply) in sent.Zip(replies))
        {
            Assert.Equal(request, probe.ReadRequest(wire.GetProperty("tuple")));
            Assert.Equal(wire.GetProperty("publisherPid").GetInt32(), reply.GetProperty("publisherPid").GetInt32());
            Assert.Equal(wire.GetProperty("clientPid").GetInt32(), reply.GetProperty("clientPid").GetInt32());
        }
        Phase0RemotePublicationContract.AssertMixedVersionPublication(probe,
            new(request, raw, before, unchanged, unchanged, expected.BeforeStorage, expected.AtApplyStorage,
                expected.BeforeStorage, new("Http", 409, "incompatible_schema", null, "None", false), observations));
    }

    /// <summary>Fixes expected post-race data from the fixture's intended independent write.</summary>
    private static Phase0MixedPublicationExpectation FrozenStaleExpectation(string competing)
    {
        var initial = FrozenExpectation(true);
        var before = initial.BeforeStorage;
        var changedTarget = before.Target with { Head = competing };
        var changedRows = new[] { before.CommittedRows[0] with { Title = "concurrent-parent" }, before.CommittedRows[1] };
        var wouldApply = new[] { changedRows[0], changedRows[1] with { Title = "published", Amount = 2.25m } };
        var atApply = initial.AtApply with
        {
            PublicRefs = Refs(competing, before.Target.Head, before.Target.Head),
            PublicHistory = initial.Before.PublicHistory.Append(new(competing, [before.Target.Head])).ToArray(),
            Generation = 8
        };
        var storage = new Phase0PublicationStoredState(changedTarget, changedRows, changedRows);
        var admission = new Phase0PublicationAdmissionEvent[]
        {
            initial.Admission[0], initial.Admission[1], initial.Admission[2],
            new("Verify", "equivalent", new(initial.Candidate.Head, changedTarget, "equivalent", wouldApply)),
            new("Epoch", "allowed"), new("ExpectedHead", "denied")
        };
        return initial with
        {
            AtApply = atApply, After = atApply, AtApplyStorage = storage, AfterStorage = storage,
            Reply = new("Http", 409, "head_changed", null, "None", false), Admission = admission
        };
    }

    /// <summary>Runs the shared two-parent lifecycle assertion on each actual interruption capture.</summary>
    /// <param name="fault">The actual physical publication interruption.</param>
    [Theory]
    [InlineData("DropReply")]
    [InlineData("BeforeRef")]
    [InlineData("AfterRef")]
    [InlineData("AfterReceipt")]
    public void NativeMixedPublicationRecoversTheExactSameRequest(string fault)
    {
        using var document = OpenPublicationCapture(fault);
        var native = document.RootElement;
        Assert.Equal(fault, native.GetProperty("fault").GetString());
        Assert.True(native.GetProperty("passed").GetBoolean());
        Assert.True(native.GetProperty("ownedChildrenExited").GetBoolean());

        var nominal = FrozenExpectation(true);
        var afterRef = fault != "BeforeRef";
        var receiptPersisted = fault is "DropReply" or "AfterReceipt";
        var interrupted = (afterRef ? nominal.After : nominal.AtApply) with
        {
            Generation = receiptPersisted ? 8 : 7,
            IntentCompleted = false,
            Receipts = receiptPersisted ? nominal.After.Receipts : []
        };
        var admission = nominal.Admission.Take(fault switch { "BeforeRef" => 7, "AfterRef" => 8, _ => 9 }).ToArray();
        var frozen = new Phase0MixedPublicationLifecycleExpectation(nominal, fault, interrupted,
            afterRef ? nominal.AfterStorage : nominal.AtApplyStorage, admission, nominal.Candidate.Head);
        Phase0RemotePublicationContract.AssertMixedVersionPublicationLifecycle(new NativeLifecycleProbe(native), frozen);
    }

    /// <summary>Reads only captured fixture events for an actual publication recovery sequence.</summary>
    private sealed class NativeLifecycleProbe(JsonElement transcript) : IPhase0MixedVersionPublicationProbe
    {
        private readonly NativePublicationProbe captured = new(transcript);
        private readonly JsonElement phase = Assert.Single(transcript.GetProperty("checks").EnumerateArray());
        private readonly JsonElement[] events = transcript.GetProperty("events").EnumerateArray().ToArray();
        private int restartIndex;

        public void Prepare(bool sourceDirty, bool hubDirty) => captured.Prepare(sourceDirty, hubDirty);
        public Phase0PublicationCandidate ReadCandidate() => captured.ReadCandidate();
        public Phase0RemotePublicationState Read(string checkpoint) => captured.Read(checkpoint);
        public Phase0PublicationStoredState ReadStorage(string checkpoint) => captured.ReadStorage(checkpoint);
        public IReadOnlyList<Phase0PublicationAdmissionEvent> ReadAdmission() => captured.ReadAdmission();
        public void Upload(Phase0PublicationRequest request) => captured.Upload(request);

        public Phase0PublicationReply Publish(Phase0PublicationRequest request, string fault)
        {
            if (fault != "None")
            {
                var result = ActualWire(request, 0);
                Assert.True(result.GetProperty("connectionLost").GetBoolean());
                Assert.False(result.TryGetProperty("status", out _));
                Assert.False(result.TryGetProperty("reply", out _));
                var boundary = phase.GetProperty("actualBoundary").GetString() switch
                {
                    "ReplyLost" => "DropReply",
                    "BeforeMove" => "BeforeRef",
                    "AfterMove" => "AfterRef",
                    "AfterReceipt" => "AfterReceipt",
                    _ => throw new InvalidOperationException("Unrecognized actual interruption boundary.")
                };
                Assert.Equal(boundary == "DropReply" ? 0 : 85, phase.GetProperty("firstExit").GetInt32());
                return new("TransportFailure", null, null, null, boundary, phase.GetProperty("firstTerminatedAtFault").GetBoolean());
            }
            var stable = captured.Read("Retried").Intent;
            return request == stable ? MeasuredReply(request, 2, "Retried") : MeasuredReply(request, 3, "Conflict");
        }

        public Phase0PublicationReply Recover(Phase0PublicationRequest request) => MeasuredReply(request, 1, "Recovered");

        public Phase0PublicationRestart Restart()
        {
            var pids = phase.GetProperty("publisherPids").EnumerateArray().Select(pid => pid.GetInt32()).ToArray();
            Assert.Equal(3, pids.Distinct().Count());
            var secondRestart = restartIndex++ != 0;
            var checkpoint = secondRestart ? "Reopened" : "Restarted";
            var independent = captured.State(checkpoint);
            return new(pids[secondRestart ? 1 : 0], pids[secondRestart ? 2 : 1],
                phase.GetProperty(secondRestart ? "recoveryPublisherExited" : "firstPublisherExited").GetBoolean(),
                independent.GetProperty("durable").ValueKind == JsonValueKind.Object);
        }

        private Phase0PublicationReply MeasuredReply(Phase0PublicationRequest request, int index, string checkpoint)
        {
            _ = ActualWire(request, index);
            return captured.ReadReply(index, checkpoint);
        }

        private JsonElement ActualWire(Phase0PublicationRequest request, int index)
        {
            var sent = events.Where(entry => entry.GetProperty("kind").GetString() == "request-sent").ElementAt(index);
            var response = events.Where(entry => entry.GetProperty("kind").GetString() == "request").ElementAt(index);
            Assert.Equal(sent.GetProperty("clientPid").GetInt32(), response.GetProperty("clientPid").GetInt32());
            Assert.Equal(sent.GetProperty("publisherPid").GetInt32(), response.GetProperty("publisherPid").GetInt32());
            Assert.Equal(request, captured.ReadRequest(sent.GetProperty("tuple")));
            return response.GetProperty("result");
        }
    }

    /// <summary>Identifies the independently pinned ancestry and target shape of a native fixture.</summary>
    /// <remarks>2026-12-04, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TR-MCP-FEDERATION-008,
    /// TEST-MCP-229. The external foreign key uses its own immutable sender and protected target roots.</remarks>
    private sealed record NativeFixtureRoots(string Root, string Common, string Raw, string Target, string Candidate,
        string TargetFingerprint);

    /// <summary>Defines expected native fixture values without reading the publication transcript.</summary>
    /// <param name="reconciled">Whether the case uses the older sender and its reconciled candidate.</param>
    /// <param name="roots">Alternate independently pinned roots where the fixture has a referenced owner table.</param>
    /// <returns>The frozen publication expectation for the selected fixture.</returns>
    private static Phase0MixedPublicationExpectation FrozenExpectation(bool reconciled, NativeFixtureRoots? roots = null)
    {
        var root = roots?.Root ?? (reconciled ? "rlm8lta4bau99a8et2p1j3bku3r8pte8" : "8vmdrnloagd2roorc5kbu9nf76maami5");
        var common = roots?.Common ?? (reconciled ? "484ngnm68j8sdtp7g56a4ou9d1dl5mj9" : "aq54onf4epi36n0f6dtm48qkvdnp3gbe");
        var raw = roots?.Raw ?? (reconciled ? "21tj050qtbugtchrtb6ntado5ris2116" : "06uabgnr29fit4f7sgm810gbanat0njg");
        var targetHead = roots?.Target ?? (reconciled ? "c8ekdrnko1ddrjifjkqakv9b8h2ckg6a" : common);
        var candidateHead = roots?.Candidate ?? (reconciled ? "s5vnfca3fcgjuq8lbk3dhg3av09cb65e" : raw);
        var request = new Phase0PublicationRequest(RequestId, NodeId, ProjectId, "main", Epoch, candidateHead, targetHead);
        var rootHistory = new Phase0HistoryPoint[] { new(root, []), new(common, [root]) };
        var sourceHistory = rootHistory.Append(new(raw, [common])).ToArray();
        var publicHistory = reconciled ? rootHistory.Append(new(targetHead, [common])).ToArray() : rootHistory;
        var candidateHistory = publicHistory.Concat([new(raw, [common]), new(candidateHead, [raw, targetHead])]).ToArray();
        var rawRows = new Phase0PublicationStoredRow[]
        {
            new(1, null, "parent", 9.25m, 7, !reconciled, null),
            new(2, 1, reconciled ? "published" : "original", reconciled ? 2.25m : 1.25m, 7, !reconciled,
                reconciled ? null : "required source value")
        };
        var candidate = new Phase0PublicationCandidate(raw, reconciled ? 1 : 2,
            [new(2, "Update", reconciled ? ["Title", "Amount"] : ["Annotation"])], rawRows);
        var publicRows = new Phase0PublicationStoredRow[]
        {
            new(1, null, "parent", 9.25m, 7, reconciled, reconciled ? "hub parent" : null),
            new(2, 1, "original", 1.25m, 7, reconciled, reconciled ? "hub data" : null)
        };
        var projected = reconciled ? new[] { publicRows[0], publicRows[1] with { Title = "published", Amount = 2.25m } } : publicRows;
        var target = new Phase0PublicationSchemaTarget(targetHead, reconciled ? 2 : 1,
            roots?.TargetFingerprint ?? (reconciled ? NewSchema : OldSchema));
        var beforeStorage = new Phase0PublicationStoredState(target, publicRows, publicRows);
        var afterStorage = reconciled ? new Phase0PublicationStoredState(target with { Head = candidateHead }, projected, projected) : beforeStorage;
        var before = new Phase0RemotePublicationState(Epoch, raw, rawRows[1].Title, "source-draft", sourceHistory,
            targetHead, "hub-draft", Refs(targetHead, targetHead, targetHead), "original", publicHistory, 7, null, [], request,
            false, [], 0);
        var atApply = before with { UploadHead = candidateHead, RecoveryRoots = [candidateHead] };
        var receipt = new Phase0PublicationReceipt(ReceiptId, request, candidateHead, 8, true);
        var after = reconciled ? atApply with
        {
            PublicRefs = Refs(candidateHead, targetHead, targetHead), PublicTitle = "published", PublicHistory = candidateHistory,
            Generation = 8, IntentCompleted = true, Receipts = [receipt]
        } : atApply;
        var verification = reconciled ? "equivalent" : "loss";
        var admission = new List<Phase0PublicationAdmissionEvent>
        {
            new("Authorization", "allowed"), new("Verify", verification, new(raw, target, verification, projected)),
            new("Fence", "allowed")
        };
        if (reconciled)
            admission.AddRange([new("Epoch", "allowed"), new("ExpectedHead", "allowed"), new("Domain", "allowed"),
                new("CommitAuthorization", "allowed"), new("MoveRef", "main"), new("PersistReceipt", "generation")]);
        var reply = new Phase0PublicationReply("Http", reconciled ? 200 : 409, reconciled ? null : "incompatible_schema",
            reconciled ? receipt : null, "None", false);
        return new(request, candidate, before, atApply, after, beforeStorage, beforeStorage, afterStorage, reply, admission);
    }

    private static Dictionary<string, string> Refs(string main, string feature, string other) =>
        new(StringComparer.Ordinal) { ["main"] = main, ["feature"] = feature, ["other"] = other };

    /// <summary>Adapts real CLI, HTTP, SQLite and process observations without copying adjacent checkpoint values.</summary>
    private sealed class NativePublicationProbe(JsonElement transcript) : IPhase0MixedVersionPublicationProbe
    {
        private static readonly JsonSerializerOptions ReadJson = new(JsonSerializerDefaults.Web);
        private readonly JsonElement[] events = transcript.GetProperty("events").EnumerateArray().ToArray();
        private readonly JsonElement lifecycle = Assert.Single(transcript.GetProperty("checks").EnumerateArray());
        private readonly Guid authenticatedNode = transcript.GetProperty("fixtureIdentity").GetProperty("nodeId").GetGuid();

        public void Prepare(bool sourceDirty, bool hubDirty)
        {
            Assert.True(sourceDirty && hubDirty);
            Assert.Equal("source-draft", Read("Before").SourceWorkingTitle);
            Assert.Equal("hub-draft", Read("Before").HubWorkingTitle);
        }

        public Phase0PublicationCandidate ReadCandidate()
        {
            var source = State("Before").GetProperty("source");
            var rows = Rows(Text(source, "committed"));
            var before = Rows(Text(Assert.Single(events, row => Text(row, "kind") == "source-candidate-base"), "rows"));
            Assert.All(before, old => Assert.Contains(rows, current => current.Id == old.Id));
            var previous = before.ToDictionary(row => row.Id);
            var changes = new List<Phase0PublicationRowChange>();
            foreach (var current in rows)
            {
                if (!previous.TryGetValue(current.Id, out var old))
                {
                    Assert.Equal("PhysicalChangedDefault", Text(transcript, "case"));
                    var operation = Assert.Single(events, entry => Text(entry, "kind") == "sender-native-projection");
                    Assert.Equal("INSERT INTO fixture (id,parent_id,title,amount) VALUES (3,1,'new row',3.75)",
                        Text(operation, "operation"));
                    changes.Add(new(current.Id, "Insert", ["Id", "ParentId", "Title", "Amount"]));
                    continue;
                }
                var fields = new List<string>();
                if (old.ParentId != current.ParentId) fields.Add("ParentId");
                if (old.Title != current.Title) fields.Add("Title");
                if (old.Amount != current.Amount) fields.Add("Amount");
                if (old.StoredRank != current.StoredRank) fields.Add("StoredRank");
                if (old.Annotation != current.Annotation) fields.Add("Annotation");
                if (fields.Count != 0) changes.Add(new(current.Id, "Update", fields));
            }
            return new(Text(source, "head"), rows[0].HasAnnotationColumn ? 2 : 1, changes, rows);
        }

        public Phase0RemotePublicationState Read(string checkpoint)
        {
            var forceUpdates = events.Where(item => Text(item, "kind") == "dolt")
                .Select(item => item.GetProperty("arguments")).SelectMany(args => args.EnumerateArray())
                .Count(arg => arg.GetString() is "-f" or "--force");
            var publicationMoves = events.Where(item => Text(item, "kind") == "host-observation")
                .Select(item => item.GetProperty("entry")).Where(item => item.TryGetProperty("nativeOperation", out _)).ToArray();
            if (Text(transcript, "case") is "Reconciled" or "StaleSchemaCompatible")
            {
                var move = Assert.Single(publicationMoves);
                Assert.Equal("merge", Text(move, "nativeOperation"));
                Assert.Equal("--ff-only", Assert.Single(move.GetProperty("arguments").EnumerateArray()).GetString());
            }
            else
                Assert.Empty(publicationMoves);

            if (checkpoint == "AtApply")
            {
                var atApply = lifecycle.GetProperty("atApply");
                Assert.Equal(0, atApply.GetProperty("pendingOrCompletedIntents").GetInt32());
                var request = ReadRequest(atApply.GetProperty("senderIntent"));
                var publicHead = Text(atApply.GetProperty("target"), "head");
                var upload = Text(atApply, "uploadHead");
                return new(request.HubEpoch, Text(atApply, "sourceHead"), Text(atApply, "sourceTitle"), Text(atApply, "sourceWorkingTitle"),
                    History(Text(atApply, "sourceHistory")), Text(atApply, "hubHead"), Text(atApply, "hubWorkingTitle"),
                    Refs(publicHead, Text(atApply, "featureHead"), Text(atApply, "otherHead")),
                    Row2(Typed(atApply.GetProperty("committedRows"))).Title, History(Text(atApply, "publicHistory")),
                    atApply.GetProperty("generation").GetInt64(), upload, [upload], request,
                    atApply.GetProperty("senderCompleted").GetBoolean(), [], forceUpdates);
            }

            var state = State(checkpoint);
            var source = state.GetProperty("source");
            var hub = state.GetProperty("hub");
            var publicStore = state.GetProperty("public");
            var right = state.GetProperty("other");
            var durable = state.GetProperty("durable");
            var actualRequest = ReadRequest(state.GetProperty("senderIntent"));
            var root = state.GetProperty("upload").GetString();
            var intents = durable.GetProperty("intents").EnumerateArray().ToArray();
            if (transcript.TryGetProperty("fault", out _) && checkpoint is "Attempted" or "Restarted")
                Assert.Equal(actualRequest, ReadDurableRequest(Assert.Single(intents)));
            foreach (var intent in intents.Where(row => Text(row, "state") != "Completed"))
            {
                Assert.Equal("Prepared", Text(intent, "state"));
                Assert.Equal(actualRequest, ReadDurableRequest(intent));
                foreach (var empty in new[] { "receiptId", "generation", "publishedHead" })
                    Assert.Equal(JsonValueKind.Null, intent.GetProperty(empty).ValueKind);
            }
            var receipts = intents.Where(row => Text(row, "state") == "Completed").Select(ReadDurableReceipt).ToArray();
            return new(actualRequest.HubEpoch, Text(source, "head"), Row2(Rows(Text(source, "committed"))).Title,
                Row2(Rows(Text(source, "working"))).Title, History(Text(source, "history")),
                Text(hub, "head"), Row2(Rows(Text(hub, "working"))).Title,
                Refs(Text(publicStore, "head"), Text(state, "feature"), Text(right, "head")),
                Row2(Rows(Text(publicStore, "committed"))).Title, History(Text(publicStore, "history")),
                durable.GetProperty("generation").GetInt64(), root, root is null ? [] : [root],
                actualRequest, state.GetProperty("senderCompleted").GetBoolean(), receipts, forceUpdates);
        }

        public Phase0PublicationStoredState ReadStorage(string checkpoint)
        {
            if (checkpoint == "AtApply")
            {
                var fenced = lifecycle.GetProperty("atApply");
                return new(fenced.GetProperty("target").Deserialize<Phase0PublicationSchemaTarget>(ReadJson)!,
                    Typed(fenced.GetProperty("committedRows")), Typed(fenced.GetProperty("workingRows")));
            }
            var state = State(checkpoint).GetProperty("public");
            var committed = Rows(Text(state, "committed"));
            return new(new(Text(state, "head"), committed[0].HasAnnotationColumn ? 2 : 1, Text(state, "fingerprint")),
                committed, Rows(Text(state, "working")));
        }

        public IReadOnlyList<Phase0PublicationAdmissionEvent> ReadAdmission() =>
            lifecycle.GetProperty("admission").Deserialize<Phase0PublicationAdmissionEvent[]>(ReadJson)!;

        public void Upload(Phase0PublicationRequest request)
        {
            Assert.Equal(request, ReadRequest(State("Uploaded").GetProperty("senderIntent")));
            Assert.Equal(request.CandidateHead, Text(State("Uploaded"), "upload"));
        }

        public Phase0PublicationReply Publish(Phase0PublicationRequest request, string fault)
        {
            Assert.Equal("None", fault);
            Assert.Equal(request, ReadRequest(State("Attempted").GetProperty("senderIntent")));
            return ReadReply(0, "Attempted");
        }

        public Phase0PublicationRestart Restart() => new(lifecycle.GetProperty("initialPublisher").GetInt32(),
            lifecycle.GetProperty("reopenedPublisher").GetInt32(), lifecycle.GetProperty("firstPublisherExited").GetBoolean(),
            State("Reopened").GetProperty("durable").ValueKind == JsonValueKind.Object);

        public Phase0PublicationReply Recover(Phase0PublicationRequest request)
        {
            Assert.Equal(request, ReadRequest(State("Retried").GetProperty("senderIntent")));
            return ReadReply(1, "Retried");
        }

        public JsonElement State(string checkpoint) =>
            Assert.Single(events.Where(item => Text(item, "kind") == "state"), item => Text(item, "name") == checkpoint);

        public Phase0PublicationReply ReadReply(int index, string checkpoint)
        {
            var response = events.Where(item => Text(item, "kind") == "request").ElementAt(index).GetProperty("result");
            Assert.Equal("2.0", Text(response, "version"));
            var body = response.GetProperty("reply");
            var status = response.GetProperty("status").GetInt32();
            var request = ReadRequest(State(checkpoint).GetProperty("senderIntent"));
            Phase0PublicationReceipt? receipt = null;
            if (status == 200)
            {
                Assert.Equal(request.RequestId, body.GetProperty("requestId").GetGuid());
                Assert.Equal(request.HubEpoch, body.GetProperty("hubEpoch").GetGuid());
                receipt = new(Text(body, "receiptId"), request, Text(body, "publishedHead"),
                    body.GetProperty("publishedGeneration").GetInt64(), true);
            }
            return new("Http", status, body.TryGetProperty("code", out var code) ? code.GetString() : null, receipt, "None", false);
        }

        public Phase0PublicationRequest ReadRequest(JsonElement input) => new(input.GetProperty("requestId").GetGuid(),
            authenticatedNode, input.GetProperty("projectId").GetGuid(), Text(input, "branch"),
            input.GetProperty("hubEpoch").GetGuid(), Text(input, "candidateHead"), Text(input, "expectedPublishedHead"));

        private static Phase0PublicationRequest ReadDurableRequest(JsonElement intent) =>
            new(intent.GetProperty("requestId").GetGuid(), intent.GetProperty("nodeId").GetGuid(),
                intent.GetProperty("projectId").GetGuid(), Text(intent, "branch"), intent.GetProperty("epoch").GetGuid(),
                Text(intent, "candidate"), Text(intent, "expected"));
        private static Phase0PublicationReceipt ReadDurableReceipt(JsonElement intent) =>
            new(Text(intent, "receiptId"), ReadDurableRequest(intent), Text(intent, "publishedHead"),
                intent.GetProperty("generation").GetInt64(), Text(intent, "state") == "Completed");

        private static Phase0PublicationStoredRow Row2(IEnumerable<Phase0PublicationStoredRow> rows) =>
            Assert.Single(rows, row => row.Id == 2);
        private static Phase0PublicationStoredRow[] Typed(JsonElement value) => value.Deserialize<Phase0PublicationStoredRow[]>(ReadJson)!;
        private static string Text(JsonElement value, string property) => value.GetProperty(property).GetString()!;
        /// <summary>Reads exact native commit parents from the independently captured Dolt result.</summary>
        public static Phase0HistoryPoint[] History(string csv) => Csv(csv).Skip(1).GroupBy(row => row[0], StringComparer.Ordinal)
            .Select(group => new Phase0HistoryPoint(group.Key, group.Select(row => row[1]).Where(parent => parent.Length != 0).ToArray())).ToArray();

        /// <summary>Reads complete typed rows from the independently captured Dolt result.</summary>
        public static Phase0PublicationStoredRow[] Rows(string csv)
        {
            var entries = Csv(csv).ToArray();
            var annotation = entries[0].Length == 6;
            return entries.Skip(1).Select(row => new Phase0PublicationStoredRow(int.Parse(row[0], CultureInfo.InvariantCulture),
                row[1].Length == 0 ? null : int.Parse(row[1], CultureInfo.InvariantCulture), row[2],
                decimal.Parse(row[3], CultureInfo.InvariantCulture), int.Parse(row[4], CultureInfo.InvariantCulture), annotation,
                annotation && row[5].Length != 0 ? row[5] : null)).ToArray();
        }

        private static IEnumerable<string[]> Csv(string csv)
        {
            using var parser = new TextFieldParser(new StringReader(csv));
            parser.SetDelimiters(",");
            parser.TrimWhiteSpace = false;
            while (!parser.EndOfData)
                yield return parser.ReadFields() ?? throw new FormatException("Missing native CSV record.");
        }
    }

    /// <summary>Reads the pinned native prototype capture for this scenario and host.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// The fixture archive retains both original capture sets from accepted Phase 0 head de7e5ab9.
    /// These cases replay the captured checkpoints independently of this run's live provider cases.</remarks>
    private static JsonDocument OpenPublicationCapture(string scenario)
    {
        const string resource = "Federation.Phase0.phase0-publication-captures.zip";
        using var resourceStream = typeof(DoltCommitBoundaryTests).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("The accepted Phase 0 publication captures are missing.");
        using var archive = new ZipArchive(resourceStream, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")?.Open()
            ?? throw new InvalidOperationException("The publication capture manifest is missing.");
        using var manifest = JsonDocument.Parse(manifestStream);

        var platform = OperatingSystem.IsWindows() ? "windows" : "linux";
        var path = $"{platform}/{scenario}.json";
        var pin = Assert.Single(manifest.RootElement.GetProperty("inputs").EnumerateArray(),
            item => string.Equals(item.GetProperty("entry").GetString(), path, StringComparison.Ordinal));
        using var capture = archive.GetEntry(path)?.Open()
            ?? throw new InvalidOperationException($"The accepted publication capture '{path}' is missing.");
        using var contents = new MemoryStream();
        capture.CopyTo(contents);
        Assert.Equal(pin.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(contents.ToArray())));

        contents.Position = 0;
        using var text = new StreamReader(contents);
        return JsonDocument.Parse(text.ReadToEnd());
    }
}