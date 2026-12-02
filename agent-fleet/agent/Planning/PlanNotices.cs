using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The few moments of a plan run that are worth telling the user about, each told once: a step was parked, the run ended
/// with steps that need the user, the plan is done, the run deadline passed. Kind is the run event's name.
/// </summary>
/// <param name="Kind">The run event's name, as the run log writes it.</param>
/// <param name="Plan">The plan's id, title and step counts at the time of the event.</param>
/// <param name="Step">The step the event is about: its id and title.</param>
/// <param name="Cause">What stopped a parked step, in a few fixed words ("check", "environment", "working-time", "no-change"...). Never output or file contents.</param>
/// <param name="AtUtc">When the event happened, in UTC.</param>
internal sealed record PlanNotice(
    string Kind,
    NoticePlan Plan,
    NoticeStep Step,
    string? Cause,
    DateTimeOffset AtUtc);

/// <summary>
/// An optional webhook (<c>notifyUrl</c> in the fleet config, off by default) for plan notices, model-results regressions and
/// weekly fit regressions.
/// The fleet is LAN-only, so the address must be on the private network: loopback, a private or link-local address, a
/// Tailscale (100.64.0.0/10) address, or a name that resolves to one. The message carries the plan's and the step's
/// titles, counts and a cause word, never a file's contents or a check's output. Redirects are not followed.
/// </summary>
internal sealed class WebhookPlanNotifier(HttpClient client, string url, ILogger logger) : IPlanNotifier, IModelRegressionNoticeSender, IWeeklyFitNoticeSender
{
    /// <summary>The longest a notice may take to send, from connecting to the answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The handler a notifier should use. The name is resolved again here, at the moment of connecting, and the connection is made
    /// to an address that was checked: a name whose answer changes between a check and the connection cannot reach a public address.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = async (context, cancellationToken) =>
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
            IPAddress? target = addresses.FirstOrDefault(IpAddressPolicy.IsPrivate);
            if (target is null || addresses.Any(address => !IpAddressPolicy.IsPrivate(address)))
            {
                throw new HttpRequestException("The notice address is not on the private network (the fleet is LAN-only).");
            }

            var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(target, context.DnsEndPoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };

    /// <summary>Why a URL cannot be a notice address, or null when it can. See <see cref="NoticeAddress.Problem"/>.</summary>
    public static string? Problem(string? url) => NoticeAddress.Problem(url);

    /// <summary>The JSON body of a plan notice: the event name, the plan and step counts, and the cause word when there is one.</summary>
    public static string Body(PlanNotice notice) => JsonSerializer.Serialize(new
    {
        @event = notice.Kind,
        planId = notice.Plan.PlanId,
        plan = notice.Plan.PlanTitle,
        stepsDone = notice.Plan.StepsDone,
        stepsParked = notice.Plan.StepsParked,
        stepsTotal = notice.Plan.StepsTotal,
        stepId = notice.Step.StepId,
        step = notice.Step.StepTitle,
        cause = notice.Cause,
        at = notice.AtUtc
    });

    /// <summary>The JSON body of a model-results regression notice.</summary>
    public static string Body(ModelRegressionNotice notice) => JsonSerializer.Serialize(new
    {
        @event = "model-results-regressed",
        node = notice.Node,
        model = notice.Model,
        previousOwnSteps = notice.PreviousStepsDoneOnOwn,
        previousSteps = notice.PreviousStepsWorked,
        currentOwnSteps = notice.CurrentStepsDoneOnOwn,
        currentSteps = notice.CurrentStepsWorked,
        weekStartUtc = notice.WeekStartUtc
    });

    /// <summary>The JSON body of a weekly fit regression notice, including a sentence for people to read.</summary>
    public static string Body(WeeklyFitNotice notice) => JsonSerializer.Serialize(new
    {
        @event = "weekly-fit-regressed",
        node = notice.Node,
        model = notice.Model,
        text = $"Weekly fit check: {notice.Node} running {notice.Model} measures worse than at its previous measurement: " +
               $"{notice.Summary}. Speed only, not coding skill.",
        since = notice.SinceUtc
    });

    /// <summary>Sends a plan notice in the background, so a slow or unreachable webhook never holds up the plan.</summary>
    public void Notify(PlanNotice notice) => _ = Task.Run(() => SendAsync(notice));

    /// <summary>Sends a plan notice. Failures are logged, never thrown.</summary>
    internal Task SendAsync(PlanNotice notice) => SendBodyAsync(Body(notice));

    /// <summary>Sends a model-results regression notice. Failures are logged, never thrown.</summary>
    public Task SendAsync(ModelRegressionNotice notice) => SendBodyAsync(Body(notice));

    /// <summary>Sends a weekly fit regression notice. Failures are logged, never thrown.</summary>
    public Task SendAsync(WeeklyFitNotice notice) => SendBodyAsync(Body(notice));

    private async Task SendBodyAsync(string body)
    {
        try
        {
            if (NoticeAddress.Problem(url) is { } problem)
            {
                logger.LogWarning("The notice was not sent: {Problem}", problem);
                return;
            }

            var uri = new Uri(url.Trim());
            IPAddress[] addresses = IPAddress.TryParse(uri.Host.Trim('[', ']'), out IPAddress? literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(uri.Host);
            if (addresses.Length == 0 || addresses.Any(address => !IpAddressPolicy.IsPrivate(address)))
            {
                logger.LogWarning("The notice was not sent: {Host} does not resolve to a private address (the fleet is LAN-only).", uri.Host);
                return;
            }

            using var cancellation = new CancellationTokenSource(Timeout);
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.PostAsync(uri, content, cancellation.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The notice to {Host} was answered with HTTP {Status}.", uri.Host, (int)response.StatusCode);
            }
        }
        catch (Exception exception)
        {
            // Fire and forget: whatever goes wrong here is logged and goes no further.
            logger.LogWarning("The notice could not be sent: {Message}", exception.Message);
        }
    }
}
