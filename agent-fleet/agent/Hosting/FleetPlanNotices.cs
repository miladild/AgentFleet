namespace AgentFleet;

internal static class FleetPlanNotices
{
    // Optional: a message to a LAN address when a plan needs the user (a step parked, the run ended with steps waiting, done,
    // the run deadline). Off unless "notifyUrl" is set in the fleet config.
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
