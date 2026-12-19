namespace MainCore.Services
{
    public static class VideoFeature
    {
        public static async Task<Result> Watch(IChromeBrowser browser, CancellationToken cancellationToken = default)
        {
            var page = browser.CurrentPage;
            var videoFeature = page.Locator("#videoFeature");
            var result = await browser.Wait(videoFeature);
            if (result.IsFailed) return result;

            var classes = await videoFeature.GetAttributeAsync("class") ?? "";
            if (classes.Contains("infoScreen"))
            {
                var checkBox = page.Locator("#videoFeature label.checkbox input[name=\"preference\"]");
                result = await browser.Click(checkBox);
                if (result.IsFailed) return result;

                var watchButton = page.Locator("#videoFeature div.buttonWrapper button");
                result = await browser.Click(watchButton);
                if (result.IsFailed) return result;
            }

            await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
            return Result.Ok();
        }
    }
}
