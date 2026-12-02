namespace AgentFleet;

/// <summary>
/// Keeps the accepted bytes of each frozen test file, named by their hash, so a restore does not depend on the copy
/// in the project folder.
/// </summary>
internal sealed partial class FleetPlanStore
{
    /// <summary>Saves the accepted bytes of a frozen test file and returns their SHA-256 name in upper case hex.</summary>
    internal string SaveFrozenContent(string planId, byte[] bytes)
    {
        if (!PlanId.IsValid(planId)) throw new ArgumentException("Invalid plan id.", nameof(planId));
        string hash = Sha256Hex.Upper(bytes);
        string folder = FrozenContentDirectory(planId);
        string path = Path.Combine(folder, hash);
        lock (_lock)
        {
            AtomicFile.WriteAllBytes(path, bytes);
        }

        return hash;
    }

    /// <summary>
    /// Reads the accepted bytes of a frozen test file by their hash. A stored copy is trusted only when its bytes still
    /// hash to its name; anything else is treated as absent.
    /// </summary>
    internal byte[]? ReadFrozenContent(string planId, string sha256)
    {
        if (!PlanId.IsValid(planId) || sha256.Length != 64 || !sha256.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F'))
        {
            return null;
        }

        string path = Path.Combine(FrozenContentDirectory(planId), sha256);
        lock (_lock)
        {
            try
            {
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                return Sha256Hex.Upper(bytes) == sha256 ? bytes : null;
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                return null;
            }
        }
    }

    private string FrozenContentDirectory(string planId) => Path.Combine(_directory, planId + ".frozen");
}
