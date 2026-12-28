using FluentResults;
using MainCore.Entities;
using MainCore.Models;
using MainCore.Services;
using MainCore.Tasks;
using MainCore.Test.Parsers;
using Microsoft.Playwright;

namespace MainCore.Test
{
    public sealed class ConquestTaskTest(PlaywrightFixture fixture) : ParserTestBase(fixture)
    {
        [Theory]
        [InlineData(false, 4, 25)]
        [InlineData(true, 4, 25)]
        [InlineData(false, 44, 25)]
        [InlineData(false, 4, 44)]
        [InlineData(true, 44, 25)]
        [InlineData(false, 41, 25)]
        [InlineData(false, 4, 41)]
        [InlineData(true, 41, 25)]
        [InlineData(true, 41, 41)]
        [InlineData(true, 4, 4)]
        [InlineData(true, 99, 25)]
        [InlineData(false, 4, 25, true)]
        [InlineData(false, 4, 25, false, "long")]
        [InlineData(false, 4, 25, false, "mutate-after-prepared")]
        [InlineData(false, 4, 25, false, "troops-mismatch")]
        [InlineData(false, 4, 25, false, "disabled-confirm")]
        [InlineData(false, 4, 25, false, "disabled-initial")]
        [InlineData(false, 4, 25, false, "late")]
        [InlineData(false, 4, 25, false, "save-overrun")]
        [InlineData(false, 4, 25, false, "save-fails")]
        [InlineData(false, 4, 25, false, "cancel")]
        [InlineData(false, 4, 25, false, "cancel-locked")]
        public async Task SendsPerWaveTargetsWithRandomFallback(
            bool unavailable, int firstTarget, int secondTarget, bool inputFails = false,
            string timingScenario = "")
        {
            await using var context = await CreateContextAsync();
            await context.RouteAsync("https://example.com/**", route => route.FulfillAsync(new()
            {
                ContentType = "text/html",
                Body = """
                    <div id="sidebarBoxVillageList"><div class="listEntry village active" data-did="2"></div>
                    <div class="quickLinks"><a data-load-tooltip="quickLink" href="/building?id=16&amp;tt=2">
                    <svg class="RallyPointSendTroops"></svg></a></div></div>
                    """,
            }));
            var mainPage = await context.NewPageAsync();
            await mainPage.GotoAsync("https://example.com/resources");
            var page = await context.NewPageAsync();
            await page.GotoAsync("https://example.com/building?id=16&tt=2");
            page.SetDefaultTimeout(3000);
            await page.SetContentAsync("""
                <div id="sidebarBoxVillageList"><div class="listEntry village active" data-did="2"></div></div>
                <div id="build"><div class="a2b"><form action="/building?id=16&amp;tt=2"></form></div></div>
                <script>
                window.waves = [];
                window.confirmed = false;
                window.unavailable = false;
                window.unavailableTarget = '4';
                window.mismatchTroops = false;
                window.disableConfirm = false;
                const form = document.querySelector('form');
                function field(name, value) {
                    return `<input type="hidden" name="${name}" value="${value}">`;
                }
                function saveTargets() {
                    for (const select of form.querySelectorAll('select')) {
                        const match = select.name.match(/troops\[(\d+)\]\[catapultTarget(\d)\]/);
                        waves[Number(match[1])]['target' + match[2]] = select.value;
                    }
                }
                function entry() {
                    const additional = waves.length > 0;
                    if (additional) form.id = 'troopSendForm';
                    form.onsubmit = event => {
                        event.preventDefault();
                        const attackType = additional
                            ? form.querySelector('input[type="hidden"][name="eventType"]')
                            : form.querySelector('input[name="eventType"]:checked');
                        if (attackType?.value !== '3')
                            throw new Error('Conquest must select Attack: Normal, not Raid');
                        const counts = Array.from({length: 11}, (_, i) =>
                            form.querySelector(`[name="troop[t${i + 1}]"]`)?.value || '0');
                        waves.push({ counts, target1: '99', target2: '' });
                        confirmPage();
                    };
                    const previous = waves.map((wave, index) =>
                        wave.counts.map((count, i) => field(`troops[${index}][t${i + 1}]`, count)).join('') +
                        field(`troops[${index}][villageId]`, '2')).join('');
                    form.innerHTML = previous + '<table id="troops"><tbody><tr><td>' +
                        Array.from({length: additional ? 10 : 11}, (_, i) =>
                        `<input name="troop[t${i + 1}]" value="${i === 2 ? '3' : i === 3 ? '' : '0'}" ${additional && i === 1 ? 'disabled' : ''}>`).join('') +
                        '</td></tr></tbody></table>' +
                        (additional
                            ? field('x', '-50') + field('y', '50') + field('eventType', '3') +
                                '<button type="submit" id="addAsWaveBtn">Add as wave</button>'
                            : '<input name="x"><input name="y"><input type="radio" name="eventType" value="3">' +
                                '<input type="radio" name="eventType" value="4" checked>' +
                                '<button type="submit">Continue</button>');
                }
                function targets(index, number) {
                    const options = [['99', 'Random'], ['4', 'Cropland'], ['25', 'Residence'], ['44', 'Command Center'], ['41', 'Horse Drinking Trough'], ['27', 'Treasury']];
                    return `<select name="troops[${index}][catapultTarget${number}]">` +
                        (number === 2 ? '<option value=""></option>' : '') +
                        options.map(([value, name]) =>
                            `<option value="${value}" ${unavailable && value === unavailableTarget ? 'disabled' : ''}>${name}</option>`).join('') +
                        '</select>';
                }
                function confirmPage() {
                    form.id = 'troopSendForm';
                    form.onsubmit = event => event.preventDefault();
                    form.innerHTML = field('eventType', '3') + field('x', '-50') + field('y', '50') +
                        waves.map((wave, index) => {
                            const prefix = `troops[${index}]`;
                            return wave.counts.map((count, i) => field(`${prefix}[t${i + 1}]`, count)).join('') +
                                field(`${prefix}[villageId]`, '2') +
                                field(`${prefix}[catapultTarget1]`, wave.target1) +
                                field(`${prefix}[catapultTarget2]`, wave.target2) +
                                (index === waves.length - 1 ? targets(index, 1) +
                                    (Number(wave.counts[7]) >= 20 ? targets(index, 2) : '') : '') +
                                `<table class="troop_details"><tbody class="infos"><tr><td>
                                  <span id="at" value="invalid-browser-time"></span>
                                 </td></tr></tbody></table>`;
                        }).join('') +
                        '<button type="submit" id="back">Edit</button>' +
                        '<button type="submit" id="copyWave">Copy wave</button>' +
                         '<button type="submit" id="addWave">Add a wave</button>' +
                         '<button type="button" id="confirmSendTroops">Confirm</button>';
                    if (window.mismatchTroops)
                        form.querySelector('input[name="troops[0][t1]"]').value = '1';
                    if (window.disableConfirm)
                        form.querySelector('#confirmSendTroops').disabled = true;
                    form.querySelector('#addWave').onclick = event => {
                        event.preventDefault(); saveTargets(); entry();
                    };
                    form.querySelector('#confirmSendTroops').onclick = () => {
                        saveTargets(); window.confirmed = true; window.confirmedAt = Date.now(); form.remove();
                    };
                }
                entry();
                </script>
                """);
            await page.EvaluateAsync("value => window.unavailable = value", unavailable);
            await page.EvaluateAsync("value => window.unavailableTarget = String(value)", firstTarget);
            await page.EvaluateAsync("value => window.mismatchTroops = value", timingScenario == "troops-mismatch");
            await page.EvaluateAsync("value => window.disableConfirm = value", timingScenario == "disabled-initial");
            var browser = Substitute.For<IChromeBrowser>();
            browser.Logger.Returns(Substitute.For<Serilog.ILogger>());
            browser.IsInitialized.Returns(true);
            var currentPage = mainPage;
            browser.CurrentPage.Returns(_ => currentPage);
            browser.Click(Arg.Any<ILocator>(), true, Arg.Any<string>()).Returns(_ =>
            {
                currentPage = page;
                return Result.Ok();
            });
            browser.CloseNewTab().Returns(_ =>
            {
                currentPage = mainPage;
                return Result.Ok();
            });
            var inputs = new List<(string? Name, string Value)>();
            browser.Input(Arg.Any<ILocator>(), Arg.Any<string>(), Arg.Any<string>()).Returns(async call =>
            {
                if (inputFails) return Result.Fail("Troop input failed.");
                var input = (ILocator)call[0];
                var value = (string)call[1];
                inputs.Add((await input.GetAttributeAsync("name"), value));
                await input.FillAsync(value);
                return Result.Ok();
            });

            var first = new long[11];
            first[0] = 19;
            first[7] = 20;
            var second = new long[11];
            second[0] = 19;
            second[7] = 1;
            var sendAt = DateTime.Now.AddSeconds(timingScenario == "late" ? 2 :
                timingScenario == "long" ? 13 : 9);
            var task = new ConquestTask.Task(new AccountId(1), new VillageId(2), -50, 50,
                [new ConquestWave(first, firstTarget, secondTarget), new ConquestWave(second, 27)],
                DateTime.Now.AddHours(2), sendAt, 0);
            DateTime? lockedAt = null;
            DateTime? preparedAt = null;
            task.Persist = () =>
            {
                if (!task.ConfirmationAttempted) return;
                lockedAt = DateTime.Now;
                if (timingScenario == "save-fails") throw new InvalidOperationException("Save failed.");
                if (timingScenario == "cancel-locked") task.RequestCancel().ShouldBeFalse();
                Thread.Sleep(timingScenario == "save-overrun" ? 3500 : 200);
            };
            var handler = new ConquestTask.HandleBehavior(new ConquestTask(browser));

            var handling = handler.HandleAsync(task, task.CancelToken).AsTask();
            while (task.Status != "Waiting to send" && !handling.IsCompleted)
                await System.Threading.Tasks.Task.Delay(10, TestContext.Current.CancellationToken);
            if (task.Status == "Waiting to send")
                preparedAt = DateTime.Now;

            if (timingScenario == "cancel")
                task.RequestCancel().ShouldBeTrue();
            if (timingScenario is "mutate-after-prepared" or "disabled-confirm")
            {
                task.Status.ShouldBe("Waiting to send");
                if (timingScenario == "mutate-after-prepared")
                    await page.EvaluateAsync("""
                        () => document.querySelector('input[name="troops[0][t1]"]').value = '1'
                        """);
                else
                    await page.EvaluateAsync("() => document.querySelector('#confirmSendTroops').disabled = true");
            }

            if (timingScenario is "save-fails" or "cancel")
            {
                if (timingScenario == "save-fails")
                    await Should.ThrowAsync<InvalidOperationException>(async () => await handling);
                else
                    await Should.ThrowAsync<OperationCanceledException>(async () => await handling);
                task.ConfirmationAttempted.ShouldBe(timingScenario == "save-fails");
                (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBeFalse();
                await browser.Received(1).CloseNewTab();
                return;
            }

            if (timingScenario == "disabled-confirm")
            {
                await Should.ThrowAsync<TimeoutException>(async () => await handling);
                task.ConfirmationAttempted.ShouldBeTrue();
                (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBeFalse();
                await browser.Received(1).CloseNewTab();
                return;
            }

            var result = await handling;
            if (timingScenario is "late" or "save-overrun")
            {
                result.IsFailed.ShouldBeTrue();
                result.Errors.ShouldContain(error => error.Message.Contains(
                    timingScenario == "late" ? "three seconds" : "send deadline"));
                task.ConfirmationAttempted.ShouldBe(timingScenario == "save-overrun");
                (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBeFalse();
                await browser.Received(1).CloseNewTab();
                return;
            }
            if (inputFails)
            {
                result.IsFailed.ShouldBeTrue();
                task.ConfirmationAttempted.ShouldBeFalse();
                (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBeFalse();
                (await page.EvaluateAsync<int>("waves.length")).ShouldBe(0);
                await browser.Received(1).CloseNewTab();
                return;
            }
            if (timingScenario == "troops-mismatch")
            {
                result.IsFailed.ShouldBeTrue();
                result.Errors.ShouldContain(error => error.Message.Contains("troop counts did not match"));
                task.ConfirmationAttempted.ShouldBeFalse();
                (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBeFalse();
                return;
            }
            if (timingScenario == "disabled-initial")
            {
                result.IsFailed.ShouldBeTrue();
                result.Errors.ShouldContain(error => error.Message.Contains("confirmation button is disabled"));
                task.ConfirmationAttempted.ShouldBeFalse();
                (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBeFalse();
                return;
            }
            await browser.Received(1).Click(Arg.Any<ILocator>(), true, Arg.Any<string>());
            await browser.DidNotReceive().OpenNewTab();
            await browser.DidNotReceive().Navigate(Arg.Any<string>());
            browser.CurrentPage.ShouldBe(mainPage);
            mainPage.Url.ShouldBe("https://example.com/resources");
            var randomUnavailable = unavailable && firstTarget == 99;
            result.IsSuccess.ShouldBe(!randomUnavailable,
                string.Join("; ", result.Errors.Select(error => error.Message)));
            (await page.EvaluateAsync<bool>("window.confirmed")).ShouldBe(!randomUnavailable);
            await browser.Received(1).CloseNewTab();
            if (randomUnavailable)
            {
                task.ConfirmationAttempted.ShouldBeFalse();
                result.Errors.ShouldContain(error => error.Message.Contains("unavailable"));
                return;
            }

            lockedAt.ShouldNotBeNull();
            preparedAt.ShouldNotBeNull();
            (sendAt - preparedAt.Value).TotalSeconds.ShouldBeGreaterThan(3);
            if (timingScenario != "long")
                (sendAt - preparedAt.Value).TotalSeconds.ShouldBeLessThan(10);
            else
                (sendAt - preparedAt.Value).TotalSeconds.ShouldBeGreaterThan(10);
            (lockedAt.Value - sendAt).TotalSeconds.ShouldBeInRange(-3, -1.5);
            var sendAtMilliseconds = new DateTimeOffset(sendAt).ToUnixTimeMilliseconds();
            var confirmedAt = await page.EvaluateAsync<double>("window.confirmedAt");
            (confirmedAt - sendAtMilliseconds).ShouldBeInRange(0, 1500);
            task.ConfirmationAttempted.ShouldBeTrue();
            task.CancelRequested.ShouldBeFalse();
            (await page.EvaluateAsync<string[]>("waves.map(wave => wave.target1)"))
                .ShouldBe([unavailable ? "99" : firstTarget.ToString(), "27"]);
            (await page.EvaluateAsync<string[]>("waves.map(wave => wave.target2)"))
                .ShouldBe([unavailable && secondTarget == firstTarget ? "99" : secondTarget.ToString(), ""]);
            task.Waves[0].CatapultTarget1.ShouldBe(firstTarget);
            task.Waves[0].CatapultTarget2.ShouldBe(secondTarget);
            (await page.EvaluateAsync<string[]>("waves.map(wave => wave.counts[7])")).ShouldBe(["20", "1"]);
            inputs.ShouldBe([
                ("x", "-50"), ("y", "50"), ("troop[t1]", "19"), ("troop[t3]", ""), ("troop[t8]", "20"),
                ("troop[t1]", "19"), ("troop[t3]", ""), ("troop[t8]", "1")
            ]);
        }
    }
}
