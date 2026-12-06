namespace AgentFleet;

/// <summary>The plan notices as built once at startup: the notifier plans use and its webhook form. Both are null when notices are off.</summary>
/// <param name="Notifier">The notifier the plan runner uses.</param>
/// <param name="Webhook">The same notifier as a webhook, which also carries the lab notices.</param>
internal sealed record FleetPlanNoticeSet(IPlanNotifier? Notifier, WebhookPlanNotifier? Webhook);

/// <summary>Sets up the plan notices, the messages that tell the user a plan needs them.</summary>
internal static class FleetPlanNotices
{
    /// <summary>
    /// Builds the optional webhook that messages the user when a plan needs them: a step parked, the run ended with steps
    /// waiting, the plan finished, or the run deadline passed. Off unless "notifyUrl" is set in the fleet config, and also
    /// off when that address is refused, which is logged.
    /// </summary>
    /// <param name="fleetConfigStore">The store that holds the fleet config.</param>
    /// <param name="loggerFactory">Creates the logger that reports a refused address.</param>
    /// <returns>The notifier and its webhook form; both are null when notices are off.</returns>
    public static (IPlanNotifier? Notifier, WebhookPlanNotifier? Webhook) Create(FleetConfigStore fleetConfigStore, ILoggerFactory loggerFactory)
    {
        IPlanNotifier? planNotifier = null;
        WebhookPlanNotifier? webhookNotifier = null;
        if (!string.IsNullOrWhiteSpace(fleetConfigStore.Current.NotifyUrl))
        {
            if (WebhookPlanNotifier.Problem(fleetConfigStore.Current.NotifyUrl) is { } notifyProblem)
            {
                loggerFactory.CreateLogger("AgentFleet.PlanNotices").LogWarning("Plan notices are off: {Problem}", notifyProblem);
            }
            else
            {
                webhookNotifier = new WebhookPlanNotifier(
                    new HttpClient(WebhookPlanNotifier.CreateHandler()) { Timeout = WebhookPlanNotifier.Timeout },
                    fleetConfigStore.Current.NotifyUrl.Trim(),
                    loggerFactory.CreateLogger("AgentFleet.PlanNotices"));
                planNotifier = webhookNotifier;
            }
        }

        return (planNotifier, webhookNotifier);
    }
}
