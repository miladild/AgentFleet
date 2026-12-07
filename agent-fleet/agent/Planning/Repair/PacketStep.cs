namespace AgentFleet;

/// <summary>What a repair round is told about its step.</summary>
/// <param name="StepText">What the step asks for and the constraints on it.</param>
/// <param name="WritablePaths">The files the step may write.</param>
/// <param name="ShowStep">False when whoever reads the packet already has the step's text.</param>
internal sealed record PacketStep(string StepText, IReadOnlyList<string> WritablePaths, bool ShowStep = true);
