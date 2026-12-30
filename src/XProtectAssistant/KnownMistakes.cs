using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>Mistakes AI models often make with MilestonePSTools that raise no error: the script runs, but its answer is
/// empty or wrong. Only patterns that are certain are listed, because each hit costs the model a second try.</summary>
public static class KnownMistakes
{
    private const RegexOptions I = RegexOptions.IgnoreCase;

    // One command with its arguments, up to the next pipe, line or block.
    private const string Rest = @"(?![\w-])[^|;\n{}]*";
    private const string Devices = "Get-Vms(?:Camera|Hardware|Microphone|Speaker|Metadata|Input|Output)";

    private static readonly Regex Sequence = new(@"\bGet-SequenceData\b", I);
    private static readonly Regex SequenceTimes = new(
        @"\bGet-SequenceData\b[\s\S]*?(?:\$\w+\.(?:StartTime|EndTime)\b|\b(?:Select-Object|Format-Table|Format-List|Sort-Object|select|ft|fl|sort)\b[^|;\n]*(?<![\w$.-])(?:StartTime|EndTime)\b)", I);
    private static readonly Regex ViewGroup = new(@"\bGet-VmsViewGroup" + Rest, I);
    // -not $_.Enabled, !$_.Enabled, $_.Enabled -eq $false, Where-Object Enabled -eq $false
    private static readonly Regex OnlyDisabled = new(
        @"\b(" + Devices + ")(?<args>" + Rest + @")\|\s*(?:Where-Object|where|\?)\s*(?:\{\s*(?:(?:-not\s*|!\s*)\(?\s*\$_\.Enabled\b|\$_\.Enabled\s+-eq\s+\$false)|(?:-Property\s+)?Enabled\s+-eq\s+\$false)", I);
    private static readonly Regex SiteVersion = new(@"\(\s*Get-VmsSite\s*\)\.Version\b|\bGet-VmsSite\s*\|\s*(?:Select-Object|select|Format-Table|ft|Format-List|fl)\b[^|;\n]*\bVersion\b", I);
    private static readonly Regex Parallel = new(@"(?:\bForEach-Object\b|\bforeach\b|%)\s+-Parallel\b", I);

    private static readonly (Regex Re, string Use)[] Deprecated =
    {
        (new(@"\b(?:Get|Set|Add|Remove)-Stream\b", I), "Get-VmsCameraStream and Set-VmsCameraStream"),
        (new(@"\b(?:Get|Set)-CameraSetting\b", I), "Get-VmsDeviceGeneralSetting, Set-VmsDeviceGeneralSetting, Get-VmsCameraStream and Set-VmsCameraStream"),
        (new(@"\b(?:Get|Set)-OverallSecurity\b", I), "Get-VmsRoleOverallSecurity and Set-VmsRoleOverallSecurity"),
    };

    /// <summary>What is wrong and what to do instead, one sentence or two for each mistake.</summary>
    public static List<string> Find(string code)
    {
        // Text and comments are not code. Line continuations join a command's arguments.
        var scan = Regex.Replace(Safety.StripLiterals(code), @"`\r?\n", " ");
        var o = new List<string>();
        if (Sequence.IsMatch(scan) && !scan.Contains("EventSequence", StringComparison.OrdinalIgnoreCase) && SequenceTimes.IsMatch(scan))
            o.Add("StartTime and EndTime are blank on what Get-SequenceData returns. " +
                  "Use $_.EventSequence.StartDateTime and $_.EventSequence.EndDateTime, which are in UTC.");
        foreach (Match m in ViewGroup.Matches(scan))
            if (Regex.IsMatch(m.Value, @"\s-Recurse\b", I) && Regex.IsMatch(m.Value, @"\s-Name\b", I))
            {
                o.Add("Get-VmsViewGroup ignores -Name when -Recurse is there too, so it returns every view group. " +
                      "Use Get-VmsViewGroup -Recurse and filter the names with Where-Object.");
                break;
            }
        foreach (Match m in OnlyDisabled.Matches(scan))
            if (!Regex.IsMatch(m.Groups["args"].Value, @"\s-EnableFilter\b", I))
            {
                o.Add($"{m.Groups[1].Value} leaves out everything that is disabled, so looking for disabled ones finds nothing. " +
                      "Add -EnableFilter Disabled and leave out the Where-Object on Enabled.");
                break;
            }
        if (SiteVersion.IsMatch(scan))
            o.Add("Get-VmsSite has no Version. Use (Get-VmsManagementServer).Version.");
        if (Parallel.IsMatch(scan))
            o.Add("ForEach-Object has no -Parallel in Windows PowerShell 5.1. Leave it out.");
        foreach (var (re, use) in Deprecated)
            if (re.Match(scan) is { Success: true } m)
                o.Add($"{m.Value} is deprecated. Use {use}.");
        return o;
    }

    private static readonly Regex OldLog = new(@"\bGet-(?:Vms)?Log\b", I);

    /// <summary>Not always a mistake: it still works before XProtect 2026 R1, so the user is told instead of the model.</summary>
    public static bool ReadsOldLog(string code) => OldLog.IsMatch(Safety.StripLiterals(code));
}
