using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed partial class Assistant
{
    // Only a message that is nothing but the question: "what can you do about the offline cameras" is a request.
    private static readonly Regex AboutRe = new(
        @"^(?:(?:hi|hello|hey)(?:\s+there)?[\s,.!]+)?(?:please\s+)?(?:" +
        @"help(?:\s+me)?|(?:so\s+)?what\s+(?:all\s+)?(?:can|do|could)\s+you\s+(?:do|help(?:\s+me)?\s+with)(?:\s+for\s+me)?|" +
        @"what\s+(?:are|r)\s+you(?:\s+(?:able\s+to\s+do|capable\s+of))?|who\s+are\s+you|what(?:'?s|\s+is)\s+this(?:\s+app)?|" +
        @"what\s+(?:can|could|should)\s+i\s+(?:ask|do)(?:\s+(?:you|here|with\s+(?:you|this)(?:\s+app)?))?(?:\s+for)?|" +
        @"what\s+are\s+your\s+(?:features|capabilities)|" +
        @"what\s+(?:can|does)\s+(?:this|the|xprotect)\s+(?:app|assistant)\s+do|how\s+(?:do\s+you|does\s+this(?:\s+app)?)\s+work|" +
        @"how\s+do\s+i\s+use\s+(?:you|this)(?:\s+app)?" +
        @")[\s?!.]*$", RegexOptions.IgnoreCase);

    /// <summary>A question about the assistant itself, such as "what can you do?" or "help".</summary>
    public static bool AsksAboutTheApp(string? text) => AboutRe.IsMatch((text ?? "").Replace('\u2019', '\'').Trim());

    /// <summary>What the app can do, listed from its own reports and actions.</summary>
    public string AboutText()
    {
        var reports = Catalog.Groups
            .Select(g => (Group: g, Labels: Catalog.Order.Select(id => Catalog.Reports[id]).Where(r => r.Group == g && !r.Changes).Select(r => r.Label).ToList()))
            .Where(g => g.Labels.Count > 0).Select(g => $"- {g.Group}: {string.Join(", ", g.Labels)}");
        var actions = Catalog.Order.Select(id => Catalog.Reports[id]).Where(r => r.Changes).Select(r => $"- {r.Label}");
        return "I help you check and manage your XProtect system. You can use the buttons, or ask in plain words.\n\n" +
               "Built-in reports, which only read:\n" + string.Join("\n", reports) + "\n\n" +
               "Built-in actions, which change XProtect:\n" + string.Join("\n", actions) + "\n\n" +
               "For anything else, the AI writes a PowerShell script for your request. A script that only reads runs straight away. " +
               "Anything that could change something is shown to you first and waits for Approve & Execute.\n\n" +
               "Try: \"which cameras are offline?\", \"how full are the disks?\", or \"every Monday at 7 save the camera report to D:\\Reports\".";
    }
}
