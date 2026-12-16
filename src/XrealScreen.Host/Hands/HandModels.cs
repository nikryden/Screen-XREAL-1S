using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

/// <summary>Where the converted MediaPipe hand models are (<c>tools/Convert-HandModels.ps1</c> → <c>artifacts/models/hands</c>).</summary>
public static class HandModels
{
    /// <summary>Environment variable that points to the model folder.</summary>
    public const string EnvironmentVariable = "XREALSCREEN_HAND_MODELS";

    /// <summary>
    /// The model folder: <paramref name="option"/>, else <see cref="EnvironmentVariable"/>, else <c>Models\hands</c> next to the
    /// program, else <c>artifacts\models\hands</c> in a parent folder (dev builds). Null when none has the models.
    /// </summary>
    public static string? Find(string? option = null)
    {
        foreach (var candidate in new[] { option, Environment.GetEnvironmentVariable(EnvironmentVariable) })
        {
            if (!string.IsNullOrEmpty(candidate))
            {
                return candidate;
            }
        }

        string beside = Path.Combine(AppContext.BaseDirectory, "Models", "hands");
        if (HandTracker.ModelsExist(beside))
        {
            return beside;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "artifacts", "models", "hands");
            if (HandTracker.ModelsExist(path))
            {
                return path;
            }
        }

        return null;
    }
}
