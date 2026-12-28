using System.Globalization;
using System.Text;
using ExcelDataReader;

namespace MainCore.Services
{
    public sealed record ConquestImportVillage(int Id, string Name, int X, int Y, int TournamentSquareLevel);

    public sealed record ConquestImportRow(
        string Sheet, int RowNumber, ConquestImportVillage Village, int TargetX, int TargetY,
        DateTime ArrivalAt, DateTime SendAt, DateTime PrepareAt, double Speed, double Boots, double Artifact,
        double Delay, int PrepareSeconds, IReadOnlyList<IReadOnlyList<long>> Troops, string Warning);

    public sealed record ConquestImportIssue(string Sheet, int RowNumber, string Message);

    public sealed record ConquestImportResult(
        IReadOnlyList<ConquestImportRow> Rows, IReadOnlyList<ConquestImportIssue> Issues,
        int OtherVillages, int RecognizedSheets, IReadOnlyList<ConquestImportIssue> Diagnostics);

    public static class ConquestExcelImport
    {
        public static Result<ConquestTask.Task> CreateTask(
            AccountId accountId, ConquestImportRow row, int? catapultTarget)
        {
            if (catapultTarget is not { } target ||
                !ConquestCatapultTargets.Options.Any(option => option.Value == target))
                return Result.Fail("Select a valid catapult target.");
            var waves = row.Troops.Select(troops => new ConquestWave(troops, target)).ToArray();
            if (waves.Length is < 1 or > ConquestWave.MaxWaves || waves.Any(wave => wave.Validate().IsFailed))
                return Result.Fail("The imported waves are invalid.");
            return Result.Ok(new ConquestTask.Task(accountId, new(row.Village.Id), row.TargetX, row.TargetY,
                waves, row.ArrivalAt, row.SendAt, row.Delay, row.Speed, row.Boots, row.Artifact, row.PrepareSeconds)
            {
                OriginName = $"{row.Village.Name} ({row.Village.X}|{row.Village.Y})",
            });
        }

        public static ConquestImportResult Read(Stream stream, IReadOnlyList<ConquestImportVillage> villages,
            DateTime now, int prepareSeconds = ConquestTask.Task.DefaultPrepareSeconds)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(prepareSeconds);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            var rows = new List<ConquestImportRow>();
            var issues = new List<ConquestImportIssue>();
            var diagnostics = new List<ConquestImportIssue>();
            var otherVillages = 0;
            var recognizedSheets = 0;
            do
            {
                var sheet = reader.Name;
                var number = 0;
                var recognized = false;
                var noteColumn = -1;
                object? delaySetting = null;
                while (reader.Read())
                {
                    number++;
                    object? Cell(int index) => index < reader.FieldCount ? reader.GetValue(index) : null;
                    if (number == 2)
                    {
                        delaySetting = Cell(14);
                    }
                    if (number == 3)
                    {
                        recognized = Text(Cell(10)).Equals("Troops", StringComparison.OrdinalIgnoreCase) &&
                            Text(Cell(13)).Equals("Time end", StringComparison.OrdinalIgnoreCase);
                        if (recognized)
                        {
                            recognizedSheets++;
                            var noteColumns = Enumerable.Range(0, reader.FieldCount)
                                .Where(index => Text(Cell(index)).Equals("Note", StringComparison.OrdinalIgnoreCase))
                                .ToArray();
                            if (noteColumns.Length == 1) noteColumn = noteColumns[0];
                            else if (noteColumns.Length > 1)
                                diagnostics.Add(new(sheet, number,
                                    "Multiple Note columns; using the Plan attack preparation time."));
                        }
                    }
                    if (!recognized || number < 6) continue;
                    if (Cell(2) is null && Cell(3) is null && Cell(10) is null && Cell(13) is null)
                        continue;

                    void Issue(string message) => issues.Add(new(sheet, number, message));
                    if (!Integer(Cell(4), out var x) || !Integer(Cell(5), out var y))
                    {
                        Issue("Origin coordinates are missing or invalid.");
                        continue;
                    }
                    var matching = villages.Where(v => v.X == x && v.Y == y).ToArray();
                    if (matching.Length == 0)
                    {
                        otherVillages++;
                        continue;
                    }
                    if (matching.Length != 1)
                    {
                        Issue("Origin coordinates match multiple villages.");
                        continue;
                    }
                    if (!Integer(Cell(2), out var targetX) || !Integer(Cell(3), out var targetY) ||
                        !Number(Cell(6), out var speed) || !Integer(Cell(7), out var fileSquare) || fileSquare < 0 ||
                        !Number(Cell(8), out var boots) || !Number(Cell(9), out var artifact) ||
                        !Number(delaySetting, out var delay) || !Arrival(Cell(13), out var arrival))
                    {
                        Issue("Target, speed, Tournament Square, bonuses, delay or arrival is missing or invalid.");
                        continue;
                    }
                    var parsed = ConquestTask.ParseTroopWaves(Text(Cell(10)));
                    if (parsed.IsFailed || parsed.Value.Count > ConquestWave.MaxWaves)
                    {
                        Issue(parsed.IsFailed ? string.Join(" ", parsed.Errors.Select(e => e.Message)) :
                            $"At most {ConquestWave.MaxWaves} waves are supported.");
                        continue;
                    }
                    var village = matching[0];
                    var calculation = ConquestPlanner.Calculate(village.X, village.Y, targetX, targetY,
                        speed, village.TournamentSquareLevel, boots, artifact, delay, arrival);
                    if (calculation.IsFailed)
                    {
                        Issue(string.Join(" ", calculation.Errors.Select(e => e.Message)));
                        continue;
                    }
                    if (calculation.Value.SendAt <= now)
                    {
                        Issue("The calculated send time has already passed.");
                        continue;
                    }
                    var rowPrepareSeconds = prepareSeconds;
                    var note = noteColumn >= 0 ? Cell(noteColumn) : null;
                    var noteError = noteColumn >= 0 && noteColumn < reader.FieldCount &&
                        reader.GetCellError(noteColumn) is not null;
                    if (noteError || Text(note).Length != 0)
                    {
                        if (!noteError && PreparationSeconds(note, out var noteSeconds))
                            rowPrepareSeconds = noteSeconds;
                        else
                            diagnostics.Add(new(sheet, number,
                                "Invalid preparation time in Note; using the Plan attack preparation time."));
                    }
                    var warning = fileSquare != village.TournamentSquareLevel
                        ? $"Tournament Square: Excel {fileSquare}, TBS {village.TournamentSquareLevel}; using TBS."
                        : "";
                    rows.Add(new(sheet, number, village, targetX, targetY, arrival, calculation.Value.SendAt,
                        ConquestTask.Task.CalculatePrepareAt(calculation.Value.SendAt, rowPrepareSeconds, now),
                        speed, boots, artifact, delay, rowPrepareSeconds, parsed.Value, warning));
                }
            } while (reader.NextResult());
            return new(rows, issues, otherVillages, recognizedSheets, diagnostics);
        }

        private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";

        private static bool Number(object? value, out double result) =>
            double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
            double.IsFinite(result);

        private static bool Integer(object? value, out int result)
        {
            result = 0;
            if (!Number(value, out var number) || number != Math.Truncate(number) ||
                number < int.MinValue || number > int.MaxValue) return false;
            result = (int)number;
            return true;
        }

        private static bool PreparationSeconds(object? value, out int result) =>
            (value is string text
                ? int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result)
                : Integer(value, out result)) && result >= 0;

        private static bool Arrival(object? value, out DateTime result)
        {
            if (value is DateTime date)
            {
                result = date;
                return true;
            }
            result = default;
            return false;
        }
    }
}
