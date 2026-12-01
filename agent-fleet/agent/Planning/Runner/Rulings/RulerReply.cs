namespace AgentFleet;

// A ruler's first reply, how long the ask took, and the activity that tracked the ask (see StepToolActivity.DescribeEnd).
internal sealed record RulerReply(StepAgentReply Reply, TimeSpan Took, StepToolActivity? Activity);
