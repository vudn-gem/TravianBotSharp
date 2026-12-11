namespace MainCore.Services
{
    public static class LostReportNavigation
    {
        public static async Task<Result<List<UnreadLostReport>>> Open(
            IChromeBrowser browser, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = browser.CurrentPage;
            var originalUrl = page.Url;
            if (!Uri.TryCreate(originalUrl, UriKind.Absolute, out var origin) ||
                origin.Scheme is not ("https" or "http"))
                return Result.Fail("Cannot determine the account server for lost report navigation.");

            var link = page.Locator("#sidebarBoxLinklist")
                .GetByRole(AriaRole.Link, new() { Name = "Lost Report", Exact = true });
            try
            {
                if (await link.CountAsync() == 1 &&
                    Uri.TryCreate(origin, await link.GetAttributeAsync("href"), out var target) &&
                    IsOffensiveList(target, origin) &&
                    await link.EvaluateAsync<bool>(@"node => !node.hasAttribute('disabled') &&
                        node.getAttribute('aria-disabled') !== 'true' && !node.closest('.disabled')"))
                {
                    var clicked = await browser.Click(link);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (clicked.IsSuccess)
                    {
                        var reports = await ReadList(page, origin);
                        if (reports.IsSuccess) return reports;
                    }
                    browser.Logger.Warning("Lost Report link did not open the expected report list; using URL fallback");
                }
                else browser.Logger.Warning("Lost Report link missing, ambiguous or unsuitable; using URL fallback");
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                browser.Logger.Warning(ex, "Lost Report link failed; using URL fallback");
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var fallback = new Uri(origin, "/report/offensive");
                var navigated = await browser.Navigate(fallback.AbsoluteUri);
                cancellationToken.ThrowIfCancellationRequested();
                if (navigated.IsSuccess)
                {
                    var reports = await ReadList(page, origin);
                    if (reports.IsSuccess) return reports;
                }
                browser.Logger.Warning("Lost Report URL did not open the expected report list; using Reports menu");
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                browser.Logger.Warning(ex, "Lost Report URL failed; using Reports menu");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var current) ||
                current.Scheme != origin.Scheme || current.Authority != origin.Authority)
            {
                var restored = await browser.Navigate(originalUrl);
                if (restored.IsFailed) return Result.Fail(restored.Errors);
                if (!Uri.TryCreate(page.Url, UriKind.Absolute, out current) ||
                    current.Scheme != origin.Scheme || current.Authority != origin.Authority)
                    return Result.Fail("Could not return to the account server for the Reports menu.");
            }
            var result = await browser.Click(page.Locator("a.reports[accesskey='5']"));
            if (result.IsFailed) return Result.Fail(result.Errors);
            cancellationToken.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(page.Url, UriKind.Absolute, out current) ||
                current.Scheme != origin.Scheme || current.Authority != origin.Authority)
                return Result.Fail("Reports menu left the account server.");
            result = await browser.Click(page.Locator("a.tabItem[href='/report/offensive']"));
            if (result.IsFailed) return Result.Fail(result.Errors);
            cancellationToken.ThrowIfCancellationRequested();
            return await ReadList(page, origin);
        }

        private static bool IsOffensiveList(Uri url, Uri origin) =>
            url.Scheme == origin.Scheme && url.Authority == origin.Authority &&
            url.AbsolutePath == "/report/offensive" && string.IsNullOrEmpty(url.Query);

        private static async Task<Result<List<UnreadLostReport>>> ReadList(IPage page, Uri origin)
        {
            if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var url) || !IsOffensiveList(url, origin))
                return Result.Fail("Offensive report list URL was not confirmed.");
            await page.Locator("a.tabItem[href='/report/offensive']")
                .WaitForAsync(new() { Timeout = 5000 });
            return await OffensiveReportParser.ReadUnreadLostReports(page);
        }
    }
}
