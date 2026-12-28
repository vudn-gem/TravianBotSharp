using System.Globalization;
using System.Reflection;
using MainCore.UI.ViewModels.Tabs;

namespace MainCore.Test
{
    public class ConquestArrivalTimeInputTest
    {
        private static readonly MethodInfo Parse = typeof(ConquestViewModel).GetMethod(
            "ParseArrivalTime", BindingFlags.Static | BindingFlags.NonPublic)!;
        private static readonly MethodInfo Format = typeof(ConquestViewModel).GetMethod(
            "FormatArrivalTime", BindingFlags.Static | BindingFlags.NonPublic)!;

        [Theory]
        [InlineData("13:04:05", 13, 0)]
        [InlineData("3:04:05", 3, 0)]
        [InlineData("13:04:05.123", 13, 123)]
        [InlineData("3:04:05.007", 3, 7)]
        public void AcceptsSecondsAndMilliseconds(string input, int hour, int milliseconds)
        {
            ((TimeOnly?)Parse.Invoke(null, [input])).ShouldBe(new TimeOnly(hour, 4, 5, milliseconds));
        }

        [Theory]
        [InlineData("13:04")]
        [InlineData("13:04:05.12")]
        [InlineData("13:04:05.1234")]
        [InlineData("24:04:05.123")]
        [InlineData("13:04:05,123")]
        public void RejectsInvalidTime(string input)
        {
            Parse.Invoke(null, [input]).ShouldBeNull();
        }

        [Fact]
        public void LoadedArrivalRoundTripsMillisecondsRegardlessOfCulture()
        {
            var originalCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                var arrival = new DateTime(2030, 1, 2, 3, 4, 5, 7);
                var text = (string)Format.Invoke(null, [arrival])!;
                text.ShouldBe("03:04:05.007");
                var parsed = (TimeOnly?)Parse.Invoke(null, [text]);
                parsed.ShouldNotBeNull();
                arrival.Date.Add(parsed.Value.ToTimeSpan()).ShouldBe(arrival);
            }
            finally
            {
                CultureInfo.CurrentCulture = originalCulture;
            }
        }
    }
}
