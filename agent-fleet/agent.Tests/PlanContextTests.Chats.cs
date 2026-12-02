using System.Text.Json;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    [Fact]
    public async Task A_plan_proposed_in_a_chat_runs_inside_that_chats_context_with_its_decisions()
    {
        string chat = NewContextId();
        var planTools = new PlanTools(Plans, Valid, (_, _, _) => Task.FromResult("Exit code: 0"), Journal);
        JsonElement steps = JsonSerializer.SerializeToElement(new[]
        {
            new { title = "Only step", detail = "do it", files = new[] { "a.txt" }, verify = "dotnet build", tier = "standard" }
        });
        using (Scope(chat))
        {
            Journal.RecordDecision("Do not touch the public API", "another team depends on it", "constraint");
            await planTools.ProposePlanAsync("Add a limiter", "Limit logins", _project, null, null, null, null, steps, default);
        }

        PlanRecord plan = Plans.List().Select(s => Plans.Get(s.Id)!).Single();
        Assert.Equal(chat, plan.ContextId);
        Plans.Approve(plan.Id, autoRetries: 0);
        string? injected = null;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            injected = Journal.BuildInjection("hub");
            File.WriteAllText(File1, "created");
            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Contains("Do not touch the public API", injected);
        Assert.Contains(Store.ListTasks(chat), t => t.Kind == "plan");
    }

    [Fact]
    public async Task A_chat_keeps_its_own_title_when_a_plan_runs_in_it_and_a_plans_own_context_is_named_after_it()
    {
        string chat = NewContextId();
        Store.UpsertMessages(chat, "My rate limiter chat", Messages(("m1", "user", "add a limiter")));
        PlanRecord inChat = Approved(Plans, Step("Only step", "a.txt"));
        Plans.Update(inChat.Id, p => p with { ContextId = chat });
        PlanRecord alone = Approved(Plans, Step("Other step", "b.txt"));

        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            File.WriteAllText(Path.Combine(_project, prompt.Contains("Other step") ? "b.txt" : "a.txt"), "x");
            return Task.FromResult("ok");
        });
        await Runner(agent).RunPlanAsync(inChat.Id, default);
        await Runner(agent).RunPlanAsync(alone.Id, default);

        Assert.Equal("My rate limiter chat", Store.GetContext(chat)!.Title);
        Assert.StartsWith("Plan: ", Store.GetContext(Plans.Get(alone.Id)!.ContextId!)!.Title);
    }

    [Fact]
    public void Deleting_a_chat_a_plan_runs_in_only_hides_it_and_keeps_the_record()
    {
        string chat = NewContextId();
        Store.UpsertMessages(chat, "Chat with a plan", Messages(("m1", "user", "add a limiter")));
        PlanRecord plan = Approved(Plans, Step("Only step", "a.txt"));
        Plans.Update(plan.Id, p => p with { ContextId = chat });
        Store.UpsertTask(chat, FleetPlanContext.PlanTaskId(plan.Id), new FleetTaskDetails("plan", PlanStatus.Approved, plan.Title));

        Assert.True(Plans.UsesContext(chat));
        Assert.False(Plans.UsesContext(NewContextId()));

        Assert.True(Store.ClearMessages(chat));

        Assert.DoesNotContain(Store.ListSessions(), s => s.Id == chat);
        Assert.NotNull(Store.GetContext(chat));
        Assert.Single(Store.ListTasks(chat));
        Assert.NotEmpty(Store.AllEvents(chat));
    }
}
