using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>What a script the AI wrote may do when someone asks from a phone. Safety.cs looks for signs of a change; that
/// is enough for the person at this PC, who may do anything there anyway. A phone has its own XProtect account, but its
/// scripts run in this PC's Windows account. So this is the other way around: a short list of what is allowed, checked on
/// PowerShell's own reading of the script. Without it, a question could read files or settings of this PC, or connect to
/// XProtect with the account of the person at the PC.</summary>
public static class PhoneSafety
{
    private static readonly HashSet<string> Shaping = new(StringComparer.OrdinalIgnoreCase)
    {
        "Select-Object", "Where-Object", "Sort-Object", "Measure-Object", "Group-Object", "ForEach-Object", "Compare-Object",
        "Format-Table", "Format-List", "Out-String", "Out-Null", "ConvertTo-Json", "ConvertTo-Csv", "Write-Output",
        "Write-Host", "Write-Warning", "Get-Date", "New-TimeSpan", "Get-Member",
        "select", "where", "?", "sort", "measure", "group", "foreach", "%", "ft", "fl", "echo",
    };

    // Reads of XProtect that do not begin with Get-Vms. Commands that take a file, return a sign-in or give an object
    // that can do more are not here.
    private static readonly HashSet<string> OtherReads = new(StringComparer.OrdinalIgnoreCase)
    {
        "Get-ItemState", "Get-CurrentDeviceStatus", "Get-VideoDeviceStatistics", "Get-CameraRecordingStats", "Get-PlaybackInfo",
        "Get-SequenceData", "Get-EvidenceLock", "Get-Bookmark", "Get-AlarmLine", "Get-AlarmStatistics", "Get-AlarmDefinition",
        "Get-EventLine", "Get-Log", "Get-UserDefinedEvent", "Get-GenericEvent", "Get-RegisteredService", "Get-WhoIsOnline",
        "Get-LicenseInfo", "Get-LicenseDetails", "Get-LicenseOverview", "Get-LicensedProducts", "Find-XProtectDevice",
        "Resolve-VmsDeviceGroupPath", "Test-VmsLicensedFeature",
    };

    private static readonly HashSet<string> NotVms = new(StringComparer.OrdinalIgnoreCase)
    {
        "Get-VmsConnectionProfile", "Get-VmsConnectionString", "Get-VmsHardwarePassword", "Get-VmsToken", "Get-VmsModuleConfig",
        "Get-VmsVmoClient", "Get-VmsIServiceRegistrationService", "Get-VmsOpenIdConfig", "Get-VmsRm",
    };

    public static bool Allowed(string command, CommandIndex index)
    {
        if (Shaping.Contains(command)) return true;
        var name = index.AliasToName.GetValueOrDefault(command.ToLowerInvariant()) ?? command;
        if (OtherReads.Contains(name)) return true;
        return name.StartsWith("Get-Vms", StringComparison.OrdinalIgnoreCase) && !NotVms.Contains(name)
               && index.Names.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    // Reads the script without running it. Everything that is not plainly listed gives an XPA_NO line.
    private const string Probe = """
        $code = [Console]::In.ReadToEnd()
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($code, [ref]$tokens, [ref]$errors)
        if (@($errors).Count) { 'XPA_NO|is not valid PowerShell' }
        if ($ast.ScriptRequirements -or $ast.ParamBlock -or $ast.DynamicParamBlock) { 'XPA_NO|has script settings' }
        $types = 'datetime', 'datetimeoffset', 'timespan', 'math', 'string', 'int', 'int32', 'int64', 'long', 'double', 'decimal', 'bool', 'guid', 'array', 'char', 'object', 'object[]', 'string[]', 'int[]', 'hashtable', 'pscustomobject', 'ordered', 'switch', 'void'
        $methods = 'ToString', 'Split', 'Replace', 'Trim', 'TrimStart', 'TrimEnd', 'ToLower', 'ToUpper', 'ToLowerInvariant', 'ToUpperInvariant', 'StartsWith', 'EndsWith', 'Contains', 'ContainsKey', 'IndexOf', 'Substring', 'PadLeft', 'PadRight',
            'AddDays', 'AddHours', 'AddMinutes', 'AddSeconds', 'AddMonths', 'AddYears', 'Subtract', 'ToUniversalTime', 'ToLocalTime', 'ToShortDateString', 'ToShortTimeString',
            'Round', 'Floor', 'Ceiling', 'Truncate', 'Max', 'Min', 'Abs', 'Parse', 'ParseExact', 'IsNullOrEmpty', 'IsNullOrWhiteSpace', 'Join', 'FromDays', 'FromHours', 'FromMinutes', 'FromSeconds', 'SpecifyKind'
        foreach ($n in $ast.FindAll({ $true }, $true)) {
            $kind = $n.GetType().Name
            switch ($kind) {
                'CommandAst' {
                    $name = $n.GetCommandName()
                    if (-not $name) { 'XPA_NO|runs something worked out while it runs' }
                    elseif ($n.InvocationOperator -ne 'Unknown') { 'XPA_NO|uses the call operator' }
                    else {
                        'XPA_USE|' + ($name -replace '\s+', ' ')
                        # "ForEach-Object Delete" would call a method by its name
                        if ($name -in 'ForEach-Object', 'foreach', '%') {
                            foreach ($e in @($n.CommandElements | Select-Object -Skip 1)) {
                                $ok = $e.GetType().Name -eq 'ScriptBlockExpressionAst' -or ($e.GetType().Name -eq 'CommandParameterAst' -and $e.ParameterName -in 'Begin', 'Process', 'End' -and -not $e.Argument)
                                if (-not $ok) { 'XPA_NO|calls something by name in ForEach-Object' }
                            }
                        }
                    }
                }
                'FileRedirectionAst' { if ($n.Location.Extent.Text -ne '$null') { 'XPA_NO|writes to a file' } }
                'InvokeMemberExpressionAst' {
                    if ($n.Member.GetType().Name -ne 'StringConstantExpressionAst') { 'XPA_NO|calls a method worked out while it runs' }
                    elseif ($n.Member.Value -notin $methods) { 'XPA_NO|calls the method ' + ($n.Member.Value -replace '\s+', ' ') }
                }
                { $_ -in 'TypeExpressionAst', 'TypeConstraintAst' } { if (($n.TypeName.FullName -replace '^System\.', '') -notin $types) { 'XPA_NO|uses the type ' + ($n.TypeName.FullName -replace '\s+', ' ') } }
                'BinaryExpressionAst' { if ("$($n.Operator)" -eq 'As' -and $n.Right.GetType().Name -ne 'TypeExpressionAst') { 'XPA_NO|makes an object of a type named in text' } }
                'VariableExpressionAst' {
                    # ${C:\file.txt} is a file and $env:NAME a setting of this PC
                    if ($n.Splatted) { 'XPA_NO|passes parameters from a variable' }
                    elseif ($n.VariablePath.IsDriveQualified) { 'XPA_NO|reads ' + ($n.VariablePath.DriveName) + ': on the PC' }
                    elseif ($n.VariablePath.UserPath -in 'ExecutionContext', 'PSCmdlet', 'PSDefaultParameterValues') { 'XPA_NO|uses $' + $n.VariablePath.UserPath }
                }
                'AssignmentStatementAst' {
                    $left = $n.Left
                    while ($left.GetType().Name -in 'ConvertExpressionAst', 'AttributedExpressionAst') { $left = $left.Child }
                    if ($left.GetType().Name -eq 'IndexExpressionAst') { $left = $left.Target }
                    if ($left.GetType().Name -notin 'VariableExpressionAst', 'ArrayLiteralAst') { 'XPA_NO|sets a property' }
                }
                'PipelineAst' { if ($n.Background) { 'XPA_NO|runs in the background' } }
                { $_ -in 'FunctionDefinitionAst', 'TypeDefinitionAst', 'UsingStatementAst', 'ConfigurationDefinitionAst', 'DynamicKeywordStatementAst', 'AttributeAst', 'DataStatementAst', 'TrapStatementAst' } { 'XPA_NO|uses ' + ($kind -replace '(Definition|Statement)?Ast$', '').ToLower() }
            }
        }
        'XPA_PHONE_DONE'
        """;

    /// <summary>Why this script may not run for a phone, or null when it may. The connection line is the app's own and
    /// has to be there exactly; the rest is checked.</summary>
    public static async Task<string?> Refusal(PowerShellRunner ps, string preamble, string code, CommandIndex index)
    {
        if (!code.StartsWith(preamble + "\n", StringComparison.Ordinal)) return "does not start with this phone's own connection";
        var body = code[(preamble.Length + 1)..];
        var changes = Safety.ClassifyScript(body, index);
        if (changes.Count > 0) return changes[0];
        return Read((await ps.RunAsync(Probe, stdin: body, timeout: 60)).Stdout, index);
    }

    internal static string? Read(string output, CommandIndex index)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (!lines.Contains("XPA_PHONE_DONE")) return "could not be checked";
        foreach (var l in lines)
        {
            if (l.StartsWith("XPA_NO|", StringComparison.Ordinal)) return l["XPA_NO|".Length..];
            if (l.StartsWith("XPA_USE|", StringComparison.Ordinal) && !Allowed(l["XPA_USE|".Length..], index))
                return "uses " + Regex.Replace(l["XPA_USE|".Length..], @"[^\w\-.\\/: ]", "");
        }
        return null;
    }
}
