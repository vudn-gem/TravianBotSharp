using System.Globalization;
using System.IO.Compression;
using MainCore.Entities;
using MainCore.Infrasturecture.Persistence;
using MainCore.Services;
using MainCore.Tasks;
using MainCore.UI.ViewModels.UserControls;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MainCore.Test
{
    public class ConquestExcelImportTest
    {
        private static readonly DateTime Now = new(2030, 1, 1, 12, 0, 0);

        [Fact]
        public void ImportsMatchingVillagesWithDefaultPreparationAndRandomTarget()
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/20/0/0/0", 3);
            var villages = new[]
            {
                new ConquestImportVillage(1, "Home", 10, 20, 10),
                new ConquestImportVillage(2, "Other", 11, 20, 5),
            };
            var result = ConquestExcelImport.Read(workbook, villages, Now);

            result.RecognizedSheets.ShouldBe(2);
            result.Rows.Count.ShouldBe(2);
            result.OtherVillages.ShouldBe(2);
            result.Issues.Count.ShouldBe(2);
            var row = result.Rows[0];
            row.Village.Id.ShouldBe(1);
            row.Troops.Single()[7].ShouldBe(20);
            row.Warning.ShouldContain("using TBS");
            row.SendAt.ShouldBe(ConquestPlanner.Calculate(10, 20, 30, 40, 6, 10, 0, 1, 0.4,
                Now.AddDays(1)).Value.SendAt);
            row.PrepareSeconds.ShouldBe(60);
            row.PrepareAt.ShouldBe(row.SendAt.AddSeconds(-60));
            var preview = new ConquestImportRowViewModel(row);
            preview.CatapultTarget.ShouldBe(99);
            preview.CatapultTargets.ShouldContain(target => target.Value == 44);
            ConquestExcelImport.CreateTask(new(1), row, null).IsFailed.ShouldBeTrue();
            ConquestExcelImport.CreateTask(new(1), row, -1).IsFailed.ShouldBeTrue();
            var task = ConquestExcelImport.CreateTask(new(1), row, preview.CatapultTarget).Value;
            task.Waves.Single().CatapultTarget1.ShouldBe(99);
            task.PrepareSeconds.ShouldBe(60);
            ConquestExcelImport.CreateTask(new(1), row, 44).Value.Waves.Single().CatapultTarget1.ShouldBe(44);
            task.SendAt.ShouldBe(row.SendAt);
            task.VillageId.Value.ShouldBe(1);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        [InlineData(999)]
        public void WorkbookCatapultSettingIsIgnored(int? code)
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", code);
            var result = ConquestExcelImport.Read(workbook,
                [new(1, "Home", 10, 20, 7)], Now);
            var row = result.Rows.Single();
            var preview = new ConquestImportRowViewModel(row);
            preview.CatapultTarget.ShouldBe(99);
            ConquestExcelImport.CreateTask(new(1), row, preview.CatapultTarget)
                .Value.Waves.Single().CatapultTarget1.ShouldBe(99);
        }

        [Fact]
        public void ImportedWavesUseSelectedTargetAndConfiguredPreparation()
        {
            const string troops = "19/0/0/0/0/0/0/1/0/0/0";
            using var workbook = Workbook(Now.AddDays(1), $"{troops},{troops}", 5);
            var row = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now, 300).Rows.Single();
            var preview = new ConquestImportRowViewModel(row);
            var task = ConquestExcelImport.CreateTask(new(1), row, preview.CatapultTarget).Value;

            row.PrepareSeconds.ShouldBe(300);
            row.PrepareAt.ShouldBe(row.SendAt.AddSeconds(-300));
            task.PrepareSeconds.ShouldBe(300);
            task.Waves.Count.ShouldBe(2);
            task.Waves.ShouldAllBe(wave => wave.CatapultTarget1 == 99);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReadsPreparationForEachRowAndSheet(bool numericNotes)
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: " note ", firstNote: "90", secondNote: "120", otherSheetNote: "180",
                numericNotes: numericNotes);
            var result = ConquestExcelImport.Read(workbook,
                [new(1, "Home", 10, 20, 7), new(2, "Other", 11, 20, 7)], Now, 300);

            result.Rows.Count.ShouldBe(3);
            result.Rows.Select(row => row.PrepareSeconds).ShouldBe([90, 120, 180]);
            result.Diagnostics.ShouldBeEmpty();
            foreach (var row in result.Rows)
            {
                row.PrepareAt.ShouldBe(row.SendAt.AddSeconds(-row.PrepareSeconds));
                new ConquestImportRowViewModel(row).TimingSettings.ShouldContain($"prepare {row.PrepareSeconds}s");
                ConquestExcelImport.CreateTask(new(1), row, 99).Value.PrepareSeconds.ShouldBe(row.PrepareSeconds);
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void EmptyNoteUsesConfiguredPreparation(string? note)
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: "Note", firstNote: note);
            var result = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now, 150);
            result.Rows.Single().PrepareSeconds.ShouldBe(150);
            result.Diagnostics.ShouldBeEmpty();
        }

        [Fact]
        public void MissingNoteHeaderUsesConfiguredPreparation()
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3, firstNote: "90");
            var result = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now, 150);
            result.Rows.Single().PrepareSeconds.ShouldBe(150);
            result.Diagnostics.ShouldBeEmpty();
        }

        [Fact]
        public void AmbiguousNoteHeadersUseConfiguredPreparation()
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: "Note", firstNote: "90", duplicateNoteHeader: true);
            var result = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now, 150);
            result.Rows.Single().PrepareSeconds.ShouldBe(150);
            result.Diagnostics.Count.ShouldBe(2);
            result.Diagnostics.ShouldAllBe(issue => issue.RowNumber == 3 && issue.Message.Contains("Multiple"));
        }

        [Theory]
        [InlineData("-1")]
        [InlineData("1.5")]
        [InlineData("60.0")]
        [InlineData("1e2")]
        [InlineData("invalid")]
        [InlineData("2147483648")]
        public void InvalidNoteUsesConfiguredPreparationAndRecordsDiagnostic(string note)
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: "Note", firstNote: note);
            var result = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now, 150);
            result.Rows.Single().PrepareSeconds.ShouldBe(150);
            result.Rows.Single().Warning.ShouldBeEmpty();
            result.Diagnostics.Single().RowNumber.ShouldBe(6);
            result.Issues.Count.ShouldBe(1);
        }

        [Fact]
        public void FormulaErrorUsesConfiguredPreparationAndRecordsDiagnostic()
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: "Note", firstNote: "#DIV/0!", firstNoteError: true);
            var result = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now, 150);
            result.Rows.Single().PrepareSeconds.ShouldBe(150);
            result.Rows.Single().Warning.ShouldBeEmpty();
            result.Diagnostics.Single().RowNumber.ShouldBe(6);
        }

        [Fact]
        public void ZeroAndLargeNoteValuesUseExistingPreparationScheduling()
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: "Note", firstNote: "0", secondNote: "2147483647");
            var rows = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now).Rows;
            rows.Count.ShouldBe(2);
            rows[0].PrepareSeconds.ShouldBe(0);
            rows[0].PrepareAt.ShouldBe(rows[0].SendAt);
            rows[1].PrepareSeconds.ShouldBe(int.MaxValue);
            rows[1].PrepareAt.ShouldBe(Now);
        }

        [Fact]
        public void ImportPreviewAndTaskRetainMilliseconds()
        {
            var arrival = Now.AddDays(1).AddMilliseconds(123);
            using var workbook = Workbook(arrival, "19/0/0/0/0/0/0/1/0/0/0", 3);
            var row = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], Now).Rows.Single();
            var preview = new ConquestImportRowViewModel(row);
            var task = ConquestExcelImport.CreateTask(new(1), row, preview.CatapultTarget).Value;

            preview.ArrivalAt.ShouldBe(arrival);
            preview.SendAt.ShouldBe(row.SendAt);
            preview.SendAt.Millisecond.ShouldBe(723);
            preview.PrepareAt.ShouldBe(row.SendAt.AddSeconds(-60));
            task.ArrivalAt.ShouldBe(preview.ArrivalAt);
            task.SendAt.ShouldBe(preview.SendAt);
            task.PrepareAt.ShouldBe(preview.PrepareAt);
        }

        [Fact]
        public void RejectsExpiredAndMalformedRows()
        {
            var villages = new[] { new ConquestImportVillage(1, "Home", 10, 20, 7) };
            using var expired = Workbook(Now.AddMinutes(1), "19/0/0/0/0/0/0/1/0/0/0", 3);
            var result = ConquestExcelImport.Read(expired, villages, Now, 120);
            result.Rows.ShouldBeEmpty();
            result.Issues.ShouldContain(issue => issue.Message.Contains("already passed"));

            using var invalid = Workbook(Now.AddDays(1), "19/0", 3);
            result = ConquestExcelImport.Read(invalid, villages, Now, 120);
            result.Rows.ShouldBeEmpty();
            result.Issues.ShouldContain(issue => issue.Message.Contains("11 non-negative"));
        }

        [Fact]
        public void ImportedPlanIsQueuedAndPersisted()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using (var context = new AppDbContext(options))
            {
                context.Database.EnsureCreated();
                context.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
                context.Villages.Add(new Village { Id = 1, AccountId = 1, Name = "Home", X = 10, Y = 20 });
                context.SaveChanges();
            }
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var now = DateTime.Now;
            using var workbook = Workbook(now.AddDays(2), "19/0/0/0/0/0/0/1/0/0/0", 3,
                noteHeader: "Note", firstNote: "150");
            var row = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], now).Rows.Single();
            var task = ConquestExcelImport.CreateTask(new(1), row, new ConquestImportRowViewModel(row).CatapultTarget).Value;

            manager.TryAdd(task).ShouldBeTrue();
            manager.GetTaskList(new(1)).OfType<ConquestTask.Task>().Single().ShouldBeSameAs(task);
            using var saved = new AppDbContext(options);
            var plan = saved.ConquestPlans.Single();
            plan.Status.ShouldBe("Scheduled");
            plan.SendAt.ShouldBe(row.SendAt);
            var restored = ConquestPlanPersistence.Restore(plan, now, true);
            restored.Waves.Single().CatapultTarget1.ShouldBe(99);
            restored.PrepareSeconds.ShouldBe(150);
            restored.PrepareAt.ShouldBe(row.SendAt.AddSeconds(-150));
        }

        private static MemoryStream Workbook(DateTime arrival, string troops, int? targetCode,
            string? noteHeader = null, string? firstNote = null, string? secondNote = null,
            string? otherSheetNote = null, bool numericNotes = false, bool duplicateNoteHeader = false,
            bool firstNoteError = false)
        {
            var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string name, string text)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
                Add("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                    </Types>
                    """);
                Add("_rels/.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """);
                Add("xl/workbook.xml", """
                    <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                      <sheets><sheet name="One" sheetId="1" r:id="rId1"/><sheet name="Two" sheetId="2" r:id="rId2"/></sheets>
                    </workbook>
                    """);
                Add("xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                      <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                      <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                    </Relationships>
                    """);
                Add("xl/styles.xml", """
                    <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                      <cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="22" applyNumberFormat="1"/></cellXfs>
                    </styleSheet>
                    """);
                var serial = arrival.ToOADate().ToString("R", CultureInfo.InvariantCulture);
                var targetCell = targetCode.HasValue ? $"""<c r="M2"><v>{targetCode}</v></c>""" : "";
                string NoteCell(string column, int row, string? value, bool cellError = false) => value is null ? "" :
                    cellError ? $"""<c r="{column}{row}" t="e"><f>1/0</f><v>{System.Security.SecurityElement.Escape(value)}</v></c>""" :
                    numericNotes
                        ? $"""<c r="{column}{row}"><v>{System.Security.SecurityElement.Escape(value)}</v></c>"""
                        : $"""<c r="{column}{row}" t="inlineStr"><is><t xml:space="preserve">{System.Security.SecurityElement.Escape(value)}</t></is></c>""";
                string Sheet(int x, string noteColumn, string? first, string? second, bool cellError = false) => $"""
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                      <row r="2">{targetCell}<c r="O2"><v>0.4</v></c></row>
                      <row r="3"><c r="K3" t="inlineStr"><is><t>Troops</t></is></c><c r="N3" t="inlineStr"><is><t>Time end</t></is></c>{(noteHeader is null ? "" : $"""<c r="{noteColumn}3" t="inlineStr"><is><t xml:space="preserve">{System.Security.SecurityElement.Escape(noteHeader)}</t></is></c>""")}{(duplicateNoteHeader ? """<c r="R3" t="inlineStr"><is><t>Note</t></is></c>""" : "")}</row>
                      <row r="6"><c r="C6"><v>30</v></c><c r="D6"><v>40</v></c><c r="E6"><v>{x}</v></c><c r="F6"><v>20</v></c><c r="G6"><v>6</v></c><c r="H6"><v>7</v></c><c r="I6"><v>0</v></c><c r="J6"><v>1</v></c><c r="K6" t="inlineStr"><is><t>{troops}</t></is></c><c r="N6" s="1"><v>{serial}</v></c>{NoteCell(noteColumn, 6, first, cellError)}</row>
                      <row r="7"><c r="C7"><v>30</v></c>{(second is null ? "" : "<c r=\"D7\"><v>40</v></c>")}<c r="E7"><v>{x}</v></c><c r="F7"><v>20</v></c>{(second is null ? "" : $"""<c r="G7"><v>6</v></c><c r="H7"><v>7</v></c><c r="I7"><v>0</v></c><c r="J7"><v>1</v></c><c r="K7" t="inlineStr"><is><t>{troops}</t></is></c><c r="N7" s="1"><v>{serial}</v></c>{NoteCell(noteColumn, 7, second)}""")}</row>
                      <row r="8"><c r="C8"><v>30</v></c><c r="E8"><v>99</v></c><c r="F8"><v>99</v></c></row>
                    </sheetData></worksheet>
                    """;
                Add("xl/worksheets/sheet1.xml", Sheet(10, "P", firstNote, secondNote, firstNoteError));
                Add("xl/worksheets/sheet2.xml", Sheet(11, "Q", otherSheetNote, null));
            }
            output.Position = 0;
            return output;
        }
    }
}
