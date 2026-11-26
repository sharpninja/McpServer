using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the fixed direct-sync assertions against independently observed native Dolt and SQLite.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229,
/// ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply.
/// The disposable runner exercises feasibility and has no product transport or dependencies.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeSchemaSyncTests(ITestOutputHelper output)
{
    /// <summary>Preserves the exact approved contract and isolates each native case.</summary>
    [Theory]
    [InlineData("older-source")]
    [InlineData("newer-source-unused")]
    [InlineData("newer-source-value")]
    [InlineData("precision")]
    [InlineData("default")]
    [InlineData("unknown")]
    [InlineData("head")]
    [InlineData("fence")]
    [InlineData("dirty")]
    [InlineData("domain")]
    [InlineData("changed-schema")]
    [InlineData("schema-revalidated")]
    [InlineData("stale")]
    public void MixedVersionDataEffect(string fixture)
    {
        using var probe = new NativeSync(output);
        Phase0SchemaSyncContract.AssertSync(fixture, probe);
    }

    /// <summary>Executes one disposable direct sync and independently reads actual persisted effects.</summary>
    private sealed class NativeSync(ITestOutputHelper output) : IPhase0SchemaSyncProbe, IDisposable
    {
        private const string Data = "syncdb";
        private const string Other = "syncother";
        private const string Control = "synccontrol";
        private const string AddedColumn = "added_value";
        private static readonly long MomentTicks = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).Ticks + 1234567;

        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly Phase0Task006NativeSql _sql = new(output);
        private readonly List<Phase0SchemaSyncAssessment> _assessments = [];
        private readonly Dictionary<string, string> _commitLabels = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _verificationLabels = new(StringComparer.Ordinal);
        private MySqlConnection? _reader;
        private Phase0SchemaSyncTarget? _atGate;
        private string _targetSchema = "";
        private string _otherHead = "";
        private string _runtime = "";
        private string _fixture = "";
        private string? _dirtyRoot;
        private string? _competingSchema;
        private bool _interleaved;

        /// <summary>Creates actual native source/destination history, typed data and protected working state.</summary>
        public void Prepare(string fixture)
        {
            _fixture = fixture;
            _stores.CreateDoltDatabase(Data);
            _stores.CreateDoltDatabase(Other);
            _runtime = ReadRuntime();
            using (var other = _stores.OpenDolt(Other))
            {
                _sql.Read(other, "CREATE TABLE unaffected (id int PRIMARY KEY, body varbinary(64) NOT NULL)");
                _sql.Read(other, "INSERT INTO unaffected VALUES (1, @p0)", new byte[] { 0, 0xff, 0xd0, 0x34 });
                _otherHead = _sql.Commit(other, "Other project fixture");
            }

            using (var control = _stores.OpenLocal(Control, create: true))
            {
                Phase0Task004NativeStateStore.Execute(control, "CREATE TABLE admission (id INTEGER PRIMARY KEY CHECK (id=1), fence INTEGER NOT NULL, attested INTEGER NOT NULL, verification_epoch INTEGER NOT NULL)");
                Phase0Task004NativeStateStore.Execute(control, "INSERT INTO admission VALUES (1, 4, @p0, 1)", fixture == "unknown" ? 0 : 1);
                Phase0Task004NativeStateStore.Execute(control, "CREATE TABLE receipts (request TEXT PRIMARY KEY, project TEXT NOT NULL, branch TEXT NOT NULL, source TEXT NOT NULL, candidate TEXT NOT NULL, result TEXT NOT NULL, previous TEXT NOT NULL, epoch INTEGER NOT NULL, outcome TEXT NOT NULL)");
                Phase0Task004NativeStateStore.Execute(control, "CREATE TABLE reviews (head TEXT NOT NULL, candidate TEXT NOT NULL, proposed_link TEXT PRIMARY KEY, validation_error TEXT NOT NULL)");
                output.WriteLine("control store={0}", control.DataSource);
            }

            using var main = _stores.OpenDolt(Data);
            _sql.Read(main, """
                CREATE TABLE work_items (
                    id varchar(32) NOT NULL PRIMARY KEY,
                    title varchar(80) NOT NULL,
                    instant_ticks bigint NOT NULL,
                    note varchar(80) NULL DEFAULT NULL
                )
                """);
            _sql.Read(main, "CREATE TABLE item_links (source_id varchar(32) NOT NULL, target_id varchar(32) NOT NULL, PRIMARY KEY(source_id, target_id))");
            // Keep the independent native decimal precision test out of the title table's merge tags.
            _sql.Read(main, "CREATE TABLE item_amounts (id varchar(32) NOT NULL PRIMARY KEY, amount decimal(10,2) NOT NULL)");
            _sql.Read(main, "INSERT INTO item_amounts VALUES ('TODO-007', 12.34), ('TODO-008', 99.98)");
            _sql.Read(main, "INSERT INTO work_items VALUES ('TODO-007', 'original', @p0, NULL), ('TODO-008', 'common', @p0, 'résumé')", MomentTicks);
            _sql.Read(main, "INSERT INTO item_links VALUES ('TODO-007', 'TODO-008')");
            RememberCommit(_sql.Commit(main, "C0 shared schema and rows"), "C0");
            _sql.Read(main, "CALL DOLT_BRANCH('incoming', 'main')");
            _sql.Read(main, "CALL DOLT_BRANCH('featurekeep', 'main')");

            using (var feature = Checkout("featurekeep"))
            {
                _sql.Read(feature, "UPDATE work_items SET title='feature-committed-ζ' WHERE id='TODO-007'");
                RememberCommit(_sql.Commit(feature, "Unpublished feature commit"), "feature-unpublished-F1");
                _sql.Read(feature, "UPDATE work_items SET title='protected-draft-β' WHERE id='TODO-007'");
            }

            var olderSource = fixture is "older-source" or "head" or "fence" or "dirty" or "schema-revalidated";
            using (var source = Checkout("incoming"))
            {
                if (!olderSource)
                {
                    AddV2Columns(source);
                }

                if (fixture == "default")
                {
                    _sql.Read(source, "ALTER TABLE work_items ALTER COLUMN note SET DEFAULT 'source-persisted-default'");
                    _sql.Read(source, "UPDATE work_items SET note=DEFAULT WHERE id='TODO-007'");
                }

                if (fixture == "newer-source-value")
                {
                    _sql.Read(source, "UPDATE work_items SET added_value='source-only-value' WHERE id='TODO-007'");
                }

                _sql.Read(source, "UPDATE work_items SET title='actual-κ' WHERE id='TODO-007'");
                if (fixture is "precision" or "changed-schema")
                {
                    _sql.Read(source, "UPDATE item_amounts SET amount=12.3456 WHERE id='TODO-007'");
                }
                if (fixture == "domain")
                {
                    _sql.Read(source, "INSERT INTO item_links VALUES ('TODO-008', 'TODO-007')");
                }

                RememberCommit(_sql.Commit(source, "A1 actual incoming values"), "A1");
            }

            _sql.Read(main, "UPDATE work_items SET title='unrelated-π' WHERE id='TODO-008'");
            if (olderSource)
            {
                AddV2Columns(main);
                _sql.Read(main, "UPDATE work_items SET added_value=CASE id WHEN 'TODO-007' THEN 'populated-local-v2' ELSE 'neighbor' END");
            }

            if (fixture == "default")
            {
                _sql.Read(main, "ALTER TABLE work_items ALTER COLUMN note SET DEFAULT 'destination-persisted-default'");
            }

            if (fixture == "changed-schema")
            {
                _sql.Read(main, "ALTER TABLE item_amounts MODIFY COLUMN amount decimal(10,4) NOT NULL");
            }

            RememberCommit(_sql.Commit(main, "D0 original destination"), "D0");
            _targetSchema = Fingerprint(main);
            using var baseline = _stores.OpenLocal(Control);
            RememberVerification(_targetSchema, ReadAdmission(baseline, "verification_epoch"), olderSource ? "schema-v2" : "schema-v1");
            if (fixture == "dirty")
            {
                _sql.Read(main, "UPDATE work_items SET title='local unsynced draft' WHERE id='TODO-007'");
                _dirtyRoot = WorkingRoot(main);
            }

            _reader = _stores.OpenDolt(Data);
        }

        /// <summary>Checks persisted native source effects and applies them under the fixture's write gate.</summary>
        public Phase0SchemaSyncReply Apply(Phase0SchemaSyncChange change)
        {
            var reply = ApplyAtGate(change);
            output.WriteLine("fixture request={0} disposition={1}", change.Request, JsonSerializer.Serialize(reply));
            return reply;
        }

        /// <summary>Reads, reassesses and applies one operation under the test-owned SQLite gate.</summary>
        private Phase0SchemaSyncReply ApplyAtGate(Phase0SchemaSyncChange change)
        {
            using var source = Checkout("incoming");
            using var destination = _stores.OpenDolt(Data);
            using var gate = _stores.OpenLocal(Control);
            _assessments.Clear();
            var initial = Target(destination, gate);
            output.WriteLine("fixture request={0} project={1} branch={2} initial={3}", change.Request, change.Project, change.Branch, JsonSerializer.Serialize(initial));
            Assert.Equal(change.CandidateHead, Label(Head(source)));
            Assert.Equal(change.SourceSchema, HasAddedColumn(source) ? 2 : 1);
            var actualSource = Assert.Single(ReadRows(source, committed: true), row => row.Id == "TODO-007");
            Assert.Equal((change.IntendedTitle, change.IntendedAmount, change.AddedValue, change.PersistedDefault),
                (actualSource.Title, actualSource.Amount, actualSource.Added, actualSource.Note));
            var assessment = Assess(initial, actualSource, gate);
            _assessments.Add(new(initial, assessment));

            AdvanceCompetingWriter();
            using var admission = gate.BeginTransaction(deferred: false);
            _atGate = Target(destination, gate, admission);
            output.WriteLine("fixture request={0} actual gate={1}", change.Request, JsonSerializer.Serialize(_atGate));
            if (initial.Head != _atGate.Head || initial.SchemaFingerprint != _atGate.SchemaFingerprint)
            {
                assessment = Assess(_atGate, actualSource, gate, admission);
                _assessments.Add(new(_atGate, assessment));
            }

            if (change.Fence != _atGate.Fence)
            {
                return new(409, "lease_lost", null);
            }

            if (initial.Head != _atGate.Head)
            {
                return new(409, "head_changed", null);
            }

            if (WorkingRoot(destination) != CommittedRoot(destination))
            {
                return new(409, "waiting_local_work", null);
            }

            if (assessment != "equivalent")
            {
                return new(409, "incompatible_schema", change.RequiredSchema > _atGate.Schema ? change.RequiredSchema : null);
            }

            if (change.ProposedLink is not null && RetainDomainReview(source, destination, gate, admission, change.ProposedLink))
            {
                admission.Commit();
                return new(202, "needs_review", null);
            }

            var prior = Head(destination);
            _sql.Read(destination, "CALL DOLT_BRANCH('syncstage', 'main')");
            using (var staged = Checkout("syncstage"))
            {
                _sql.Read(staged, "CALL DOLT_MERGE('--no-ff', '--no-commit', 'incoming')");
                if (initial.Schema == 1)
                {
                    _sql.Read(staged, "ALTER TABLE work_items DROP COLUMN added_value");
                    _sql.Read(staged, "ALTER TABLE item_amounts MODIFY COLUMN amount decimal(10,2) NOT NULL");
                }

                _sql.Read(staged, "CALL DOLT_ADD('-A')");
                _sql.Read(staged, "CALL DOLT_COMMIT('-m', 'D1 apply verified mixed-schema effect')");
                using var independentStage = Checkout("syncstage");
                Assert.Equal(_targetSchema, Fingerprint(independentStage));
                Assert.Equal(new[] { "D0", "A1" }, ReadParents(independentStage, Head(independentStage)));
                var targetRows = ReadRows(destination, committed: true);
                var expectedRows = targetRows.Select(row => row.Id == actualSource.Id
                    ? row with { Title = actualSource.Title, Amount = actualSource.Amount }
                    : row);
                Assert.Equal(expectedRows, ReadRows(independentStage, committed: true));
                Assert.Equal(ReadLinks(destination), ReadLinks(independentStage));
            }

            _sql.Read(destination, "CALL DOLT_MERGE('--ff-only', 'syncstage')");
            using var observer = _stores.OpenDolt(Data);
            var result = Head(observer);
            Assert.Equal(new[] { "D0", "A1" }, ReadParents(observer, result));
            RememberCommit(result, "D1");

            using var receipt = gate.CreateCommand();
            receipt.Transaction = admission;
            receipt.CommandText = "INSERT INTO receipts VALUES ($request, $project, $branch, $source, $candidate, $result, $previous, $epoch, 'applied')";
            foreach (var field in new (string Key, object Value)[] {
                ("$request", change.Request), ("$project", change.Project), ("$branch", change.Branch), ("$source", change.Source),
                ("$candidate", Head(source)), ("$result", result), ("$previous", prior), ("$epoch", change.HubEpoch) })
            {
                receipt.Parameters.AddWithValue(field.Key, field.Value);
            }

            Assert.Equal(1, receipt.ExecuteNonQuery());
            admission.Commit();
            return new(200, "applied", null);
        }

        /// <summary>Reads the original observer's current native rows and working roots.</summary>
        public Phase0SchemaSyncSnapshot Read() => Snapshot(_reader!, "reader-1");

        /// <summary>Returns the recorded results of compatibility checks backed by native queries.</summary>
        public Phase0SchemaSyncAssessment[] ReadAssessments()
        {
            output.WriteLine("fixture request assessments={0}", JsonSerializer.Serialize(_assessments));
            return [.. _assessments];
        }

        /// <summary>Returns the target found while the fixture's SQLite admission gate was held.</summary>
        public Phase0SchemaSyncTarget? ReadTargetAtGate() => _atGate;

        /// <summary>Disposes the original reader and reopens separate nonpooled storage connections.</summary>
        public Phase0SchemaSyncSnapshot ReopenAndRead()
        {
            var firstConnection = _reader!.ServerThread;
            _reader.Dispose();
            _reader = null;
            using var fresh = _stores.OpenDolt(Data);
            Assert.NotEqual(firstConnection, fresh.ServerThread);
            return Snapshot(fresh, "reader-2");
        }

        /// <summary>Disposes an observer left open by an early failed assertion.</summary>
        public void Dispose() => _reader?.Dispose();

        /// <summary>Probes complete row representability rather than equality of schema versions.</summary>
        private string? Assess(Phase0SchemaSyncTarget target, Phase0SchemaEvolutionRow source, SqliteConnection control,
            SqliteTransaction? gate = null)
        {
            if (ReadAdmission(control, "attested", gate) != 1)
            {
                return null;
            }

            return (source.Added is null || target.Schema >= 2)
                && decimal.Round(source.Amount, target.DecimalScale) == source.Amount
                && (source.Note is null || source.Note == target.NoteDefault)
                ? "equivalent"
                : "unrepresentable";
        }

        /// <summary>Observes target schema, graph, row image and run-scoped review and receipts.</summary>
        private Phase0SchemaSyncSnapshot Snapshot(MySqlConnection destination, string reader)
        {
            using var source = Checkout("incoming");
            using var feature = Checkout("featurekeep");
            using var other = _stores.OpenDolt(Other);
            using var durable = _stores.OpenLocal(Control);
            var head = Head(destination);
            var workingHash = WorkingRoot(destination);
            var headHash = CommittedRoot(destination);
            var isDirty = workingHash != headHash;
            var working = !isDirty ? "working-" + Label(head) : workingHash == _dirtyRoot ? "working-draft" : workingHash;
            var dirtyRow = isDirty ? Assert.Single(ReadRows(destination, committed: false), row => row.Id == "TODO-007") : null;
            var otherBytes = Assert.IsType<byte[]>(_sql.Read(other, "SELECT body FROM unaffected WHERE id=1").Single().Single()[0]);
            var otherHead = Head(other);
            Assert.Equal(new byte[] { 0, 0xff, 0xd0, 0x34 }, otherBytes);
            Assert.Equal(_otherHead, otherHead);
            var featureRows = ReadRows(feature, committed: false);
            var target = Target(destination, durable);
            var rows = ReadRows(destination, committed: true);
            var links = ReadLinks(destination);
            var currentSchema = Fingerprint(destination);
            output.WriteLine("observer={0} serverThread={1} sqlite={2} nativeSchema={3}", reader, destination.ServerThread, durable.DataSource, currentSchema);
            return new(target, working, "other-project-exact", Label(Head(feature)),
                Assert.Single(featureRows, row => row.Id == "TODO-007").Title, Label(Head(source)), rows, links,
                ReadParents(destination, head), ReadReceipt(durable), currentSchema == (_competingSchema ?? _targetSchema) ? 0 : 1,
                ReadRuntime() == _runtime ? 0 : 1, reader, dirtyRow,
                Assert.Single(ReadRows(source, committed: true), row => row.Id == "TODO-007"), ReadReview(durable));
        }

        /// <summary>Applies the one competing operation between the initial assessment and sealed gate read.</summary>
        private void AdvanceCompetingWriter()
        {
            if (_interleaved)
            {
                return;
            }

            _interleaved = true;
            switch (_fixture)
            {
                case "head":
                    using (var competing = _stores.OpenDolt(Data))
                    {
                        _sql.Read(competing, "CALL DOLT_COMMIT('--allow-empty', '-m', 'D-new independent ref move')");
                        RememberCommit(Head(competing), "D-new");
                    }
                    break;
                case "fence":
                    using (var competing = _stores.OpenLocal(Control))
                    {
                        Phase0Task004NativeStateStore.Execute(competing, "UPDATE admission SET fence=fence+1 WHERE id=1");
                        output.WriteLine("competing writer persisted fence={0}", ReadAdmission(competing, "fence"));
                    }
                    break;
                case "changed-schema":
                    NarrowDestination();
                    break;
                case "schema-revalidated":
                    ChangeVerificationEvidence(available: true, label: "v2-unrelated-metadata");
                    break;
                case "stale":
                    ChangeVerificationEvidence(available: false, label: "v1-evidence-withdrawn");
                    break;
            }
        }

        /// <summary>Independently observes native physical DDL before and after its competing Dolt commit.</summary>
        private void NarrowDestination()
        {
            using var competing = _stores.OpenDolt(Data);
            var originalHead = Head(competing);
            var originalRoot = CommittedRoot(competing);
            Assert.Equal(originalRoot, WorkingRoot(competing));

            _sql.Read(competing, "ALTER TABLE item_amounts MODIFY COLUMN amount decimal(10,2) NOT NULL");
            using (var held = _stores.OpenDolt(Data))
            {
                Assert.Equal(originalHead, Head(held));
                Assert.Equal(originalRoot, CommittedRoot(held));
                Assert.NotEqual(originalRoot, WorkingRoot(held));
                Assert.Equal("2", Column(held, "item_amounts", "amount", "NUMERIC_SCALE"));
            }

            var committed = _sql.Commit(competing, "D-new competing precision DDL");
            using var settled = _stores.OpenDolt(Data);
            Assert.Equal(committed, Head(settled));
            Assert.NotEqual(originalHead, committed);
            Assert.NotEqual(originalRoot, CommittedRoot(settled));
            Assert.Equal(CommittedRoot(settled), WorkingRoot(settled));
            RememberCommit(committed, "D-new");
            var schema = Fingerprint(settled);
            Assert.NotEqual(_targetSchema, schema);
            _competingSchema = schema;
            using var verification = _stores.OpenLocal(Control);
            RememberVerification(schema, ReadAdmission(verification, "verification_epoch"), "v1-narrowed");
        }

        /// <summary>Changes only persisted test evidence metadata and observes unchanged native data and schema.</summary>
        private void ChangeVerificationEvidence(bool available, string label)
        {
            using var prior = _stores.OpenDolt(Data);
            var priorHead = Head(prior);
            var priorRoot = WorkingRoot(prior);
            using (var competing = _stores.OpenLocal(Control))
            {
                Phase0Task004NativeStateStore.Execute(competing,
                    "UPDATE admission SET verification_epoch=verification_epoch+1, attested=@p0 WHERE id=1", available ? 1 : 0);
                output.WriteLine("fixture-only verifier wrote new epoch with availability={0}", available);
            }

            using var actualVerification = _stores.OpenLocal(Control);
            var epoch = ReadAdmission(actualVerification, "verification_epoch");
            Assert.Equal(2, epoch);
            Assert.Equal(available ? 1 : 0, ReadAdmission(actualVerification, "attested"));
            using var verified = _stores.OpenDolt(Data);
            Assert.Equal(priorHead, Head(verified));
            Assert.Equal(priorRoot, WorkingRoot(verified));
            var nativeSchema = Fingerprint(verified);
            Assert.Equal(_targetSchema, nativeSchema);
            RememberVerification(nativeSchema, epoch, label);
        }

        /// <summary>Pins a verification identity to the raw native shape and separately observed fixture evidence.</summary>
        private void RememberVerification(string physicalSchema, long evidenceEpoch, string label)
        {
            var identity = VerificationIdentity(physicalSchema, evidenceEpoch);
            Assert.DoesNotContain(label, _verificationLabels.Values);
            _verificationLabels.Add(identity, label);
            output.WriteLine("fixture verification {0}={1} physicalSchema={2} evidenceEpoch={3}", label, identity, physicalSchema, evidenceEpoch);
        }

        /// <summary>Separates native schema identity from test-only verification evidence generation.</summary>
        private static string VerificationIdentity(string physicalSchema, long evidenceEpoch) =>
            string.Concat(physicalSchema, "/", evidenceEpoch.ToString(CultureInfo.InvariantCulture));

        /// <summary>Verifies actual dependency reachability and records the exact rejected edge in SQLite.</summary>
        private bool RetainDomainReview(MySqlConnection source, MySqlConnection target, SqliteConnection control,
            SqliteTransaction transaction, string proposedLink)
        {
            Assert.Contains(proposedLink, ReadLinks(source));
            var edge = proposedLink.Split("->", StringSplitOptions.None);
            Assert.Equal(2, edge.Length);
            var wouldCycle = _sql.Read(target, """
                WITH RECURSIVE reachable(id) AS (
                    SELECT target_id FROM item_links WHERE source_id=@p0
                    UNION DISTINCT
                    SELECT item_links.target_id FROM item_links JOIN reachable ON item_links.source_id=reachable.id
                )
                SELECT COUNT(*) FROM reachable WHERE id=@p1
                """, edge[1], edge[0]).Single().Single()[0];
            if (Convert.ToInt64(wouldCycle, CultureInfo.InvariantCulture) == 0)
            {
                return false;
            }

            using var review = control.CreateCommand();
            review.Transaction = transaction;
            review.CommandText = "INSERT INTO reviews VALUES ($head, $candidate, $proposed, 'dependency_cycle')";
            review.Parameters.AddWithValue("$head", Head(target));
            review.Parameters.AddWithValue("$candidate", Head(source));
            review.Parameters.AddWithValue("$proposed", proposedLink);
            Assert.Equal(1, review.ExecuteNonQuery());
            return true;
        }

        /// <summary>Reads the durable domain-review attachment through a separate SQLite observer.</summary>
        private Phase0SchemaSyncReview? ReadReview(SqliteConnection control)
        {
            using var command = control.CreateCommand();
            command.CommandText = "SELECT head, candidate, proposed_link, validation_error FROM reviews";
            using var rows = command.ExecuteReader();
            if (!rows.Read())
            {
                output.WriteLine("native SQLite domain review: none");
                return null;
            }

            output.WriteLine("native SQLite domain review: {0}", JsonSerializer.Serialize(Enumerable.Range(0, rows.FieldCount).Select(rows.GetValue).ToArray()));
            var review = new Phase0SchemaSyncReview(Label(rows.GetString(0)), Label(rows.GetString(1)), rows.GetString(2), rows.GetString(3));
            Assert.False(rows.Read());
            return review;
        }

        /// <summary>Reads the actual current working root for the gate instead of treating an expected head as clean.</summary>
        private string WorkingRoot(MySqlConnection connection) => _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('WORKING')");

        /// <summary>Reads the actual committed root corresponding to the current head.</summary>
        private string CommittedRoot(MySqlConnection connection) => _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('HEAD')");

        /// <summary>Reads exact committed dependency edges from the selected project branch.</summary>
        private string[] ReadLinks(MySqlConnection connection) =>
            _sql.Read(connection, "SELECT CONCAT(source_id, '->', target_id) FROM item_links AS OF 'HEAD' ORDER BY source_id,target_id")
                .Single().Select(row => Assert.IsType<string>(row[0])).ToArray();

        /// <summary>Reads the durable apply receipt through its independently opened nonpooled SQLite connection.</summary>
        private Phase0SchemaSyncReceipt? ReadReceipt(SqliteConnection durable)
        {
            using var command = durable.CreateCommand();
            command.CommandText = "SELECT request, project, branch, source, candidate, result, previous, epoch, outcome FROM receipts";
            using var rows = command.ExecuteReader();
            if (!rows.Read())
            {
                output.WriteLine("native SQLite apply receipt: none");
                return null;
            }

            output.WriteLine("native SQLite apply receipt: {0}", JsonSerializer.Serialize(Enumerable.Range(0, rows.FieldCount).Select(rows.GetValue).ToArray()));
            var receipt = new Phase0SchemaSyncReceipt(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                Label(rows.GetString(4)), Label(rows.GetString(5)), Label(rows.GetString(6)), rows.GetInt32(7), rows.GetString(8));
            Assert.False(rows.Read());
            return receipt;
        }

        /// <summary>Queries actual SQL metadata for optional-column presence, decimal scale and persisted default.</summary>
        private Phase0SchemaSyncTarget Target(MySqlConnection connection, SqliteConnection control, SqliteTransaction? gate = null)
        {
            var schema = HasAddedColumn(connection) ? 2 : 1;
            var scale = int.Parse(Column(connection, "item_amounts", "amount", "NUMERIC_SCALE"), CultureInfo.InvariantCulture);
            var noteDefault = Column(connection, "work_items", "note", "COLUMN_DEFAULT");
            var fingerprint = Fingerprint(connection);
            var verification = VerificationIdentity(fingerprint, ReadAdmission(control, "verification_epoch", gate));
            return new(schema, _verificationLabels.GetValueOrDefault(verification, verification), Label(Head(connection)),
                ReadAdmission(control, "fence", gate), scale, noteDefault == "NULL" ? null : noteDefault.Trim('\''));
        }

        /// <summary>Reads one of the fixed metadata values while retaining its native query result.</summary>
        private string Column(MySqlConnection connection, string table, string name, string field) =>
            Assert.IsType<string>(_sql.Read(connection, $"SELECT COALESCE(CAST({field} AS CHAR), 'NULL') FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@p0 AND COLUMN_NAME=@p1", table, name).Single().Single()[0]);

        /// <summary>Measures a schema as the hash of its actual SHOW CREATE output.</summary>
        private string Fingerprint(MySqlConnection connection)
        {
            var schema = string.Join("\n", new[] { "work_items", "item_amounts", "item_links" }.Select(table =>
                Assert.IsType<string>(_sql.Read(connection, $"SHOW CREATE TABLE {table}").Single().Single()[1])));
            return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(schema)));
        }

        /// <summary>Reads typed native row values as committed or working independently of the mutation response.</summary>
        private Phase0SchemaEvolutionRow[] ReadRows(MySqlConnection connection, bool committed)
        {
            var added = HasAddedColumn(connection) ? AddedColumn : "NULL";
            var revision = committed ? " AS OF 'HEAD'" : "";
            return _sql.Read(connection, $"SELECT w.id,w.title,a.amount,w.instant_ticks,w.note,{added} FROM work_items{revision} w JOIN item_amounts{revision} a ON w.id=a.id ORDER BY w.id")
                .Single().Select(row => new Phase0SchemaEvolutionRow(Assert.IsType<string>(row[0]), Assert.IsType<string>(row[1]),
                    Assert.IsType<decimal>(row[2]), new DateTimeOffset(Assert.IsType<long>(row[3]), TimeSpan.Zero),
                    row[4] as string, row[5] as string)).ToArray();
        }

        /// <summary>Reads an owned native gate field and logs its typed SQLite value.</summary>
        private long ReadAdmission(SqliteConnection control, string field, SqliteTransaction? gate = null)
        {
            using var command = control.CreateCommand();
            command.Transaction = gate;
            command.CommandText = $"SELECT {field} FROM admission WHERE id=1";
            var value = Assert.IsType<long>(command.ExecuteScalar());
            output.WriteLine("native SQLite {0}: {1}", command.CommandText, value);
            return value;
        }

        /// <summary>Reads native ancestry and normalizes only previously pinned immutable commit labels.</summary>
        private string[] ReadParents(MySqlConnection connection, string head) =>
            _sql.Read(connection, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index", head)
                .Single().Select(row => Label(Assert.IsType<string>(row[0]))).ToArray();

        /// <summary>Reads the selected native commit hash.</summary>
        private string Head(MySqlConnection connection) => _sql.Cell(connection, "SELECT HASHOF('HEAD')");

        /// <summary>Declares an injective immutable fixture label and logs its actual native commit hash.</summary>
        private void RememberCommit(string hash, string label)
        {
            Assert.DoesNotContain(label, _commitLabels.Values);
            _commitLabels.Add(hash, label);
            output.WriteLine("native commit {0}={1}", label, hash);
        }

        /// <summary>Normalizes known fixture hashes and passes unknown observed hashes through to the assertion.</summary>
        private string Label(string hash) => _commitLabels.GetValueOrDefault(hash, hash);

        /// <summary>Checks whether actual current Dolt metadata supports the optional version-two field.</summary>
        private bool HasAddedColumn(MySqlConnection connection) =>
            _sql.Cell(connection, "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='work_items' AND COLUMN_NAME='added_value'") == "1";

        /// <summary>Creates the precise disposable version-two typed schema on the selected branch.</summary>
        private void AddV2Columns(MySqlConnection connection)
        {
            _sql.Read(connection, "ALTER TABLE item_amounts MODIFY COLUMN amount decimal(10,4) NOT NULL");
            _sql.Read(connection, "ALTER TABLE work_items ADD COLUMN added_value varchar(80) NULL DEFAULT NULL");
        }

        /// <summary>Opens a distinct nonpooled session and switches it to one fixed fixture branch.</summary>
        private MySqlConnection Checkout(string branch)
        {
            var connection = _stores.OpenDolt(Data);
            try
            {
                _sql.Read(connection, "CALL DOLT_CHECKOUT(@p0)", branch);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>Hashes the owned runner executable observed at a native read boundary.</summary>
        private string ReadRuntime()
        {
            var path = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_DOLT_OWNERSHIP")!;
            using var owner = JsonDocument.Parse(File.ReadAllText(path));
            var process = owner.RootElement.GetProperty("processId").GetInt32();
            using var live = System.Diagnostics.Process.GetProcessById(process);
            using var executable = File.OpenRead(live.MainModule!.FileName);
            var hash = Convert.ToHexString(SHA256.HashData(executable));
            output.WriteLine("native runtime pid={0} birth={1:O} sha256={2}", process, live.StartTime, hash);
            return FormattableString.Invariant($"{process}:{live.StartTime.Ticks}:{hash}");
        }
    }
}