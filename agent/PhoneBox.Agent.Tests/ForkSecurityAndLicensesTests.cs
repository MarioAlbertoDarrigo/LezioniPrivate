using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

[Collection("Shortcut lock hooks")]
public sealed class ForkSecurityAndLicensesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-fork-sec-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && (!File.Exists(Path.Combine(dir.FullName, "LICENSE")) || !Directory.Exists(Path.Combine(dir.FullName, "android"))))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void K1_M1_PO6_RemovedAiClassesConfigPropertiesTriggersPresetsAndZeroLegacyAssistantResidues()
    {
        const string wbPascal = "Work" + "Buddy";
        const string wbCamel = "work" + "Buddy";
        const string wbLower = "work" + "buddy";

        var asm = typeof(AgentConfig).Assembly;
        string[] forbiddenTypes =
        [
            "ClaudeHook", "ClaudeTranscript", "AiActivity",
            "CodexHook", "CodexBar", "CodexQuota",
            "CursorHook", "GrokQuota",
            "QuotaMonitor", "SessionMonitor",
            "OpenCodeApprovals", "OpenCodeServices", "OpenCodeSessions",
            "VibeApprovals", "VibeQuota", "ClineQuota", "CommandCodeQuota",
            "MiniMaxQuota", "OllamaQuota", "ZaiQuota",
            wbPascal + "Hook", wbPascal + "Always", wbPascal + "Sessions", wbPascal + "Approvals",
            "PiHook", "CopilotApprovals", "HookPorts", "HermesOffice",
            "ClaudeConfig", "CodexBarConfig", "CursorConfig", "GrokBotConfig",
            wbPascal + "Config", "OpenCodeConfig", "PiConfig", "GentleShellConfig",
            "AntigravityConfig", "VibeConfig", "ClineConfig", "CommandCodeConfig", "HermesConfig",
        ];
        foreach (var typeName in forbiddenTypes)
            Assert.Null(asm.GetType($"PhoneBox.Agent.{typeName}"));

        Assert.Equal("cpu-above", new RuleCondition().When);
        Assert.DoesNotContain("session-waiting", RuleConfig.Triggers);
        Assert.DoesNotContain("session-busy", RuleConfig.Triggers);
        Assert.DoesNotContain("quota-above", RuleConfig.Triggers);

        var cfg = new AgentConfig();
        Assert.False(cfg.EnableOptionalInternetFeatures);
        Assert.False(cfg.WeatherEnabled);
        Assert.False(cfg.Weather.Enabled);
        Assert.Equal("MarioAlbertoDarrigo/LezioniPrivate", cfg.Updates.Repo);
        Assert.Equal("https://github.com/MarioAlbertoDarrigo/LezioniPrivate/releases", PairingCodes.ReleasesUrl);

        var publicJson = JsonSerializer.Serialize(cfg.ToPublic(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        using var publicDoc = JsonDocument.Parse(publicJson);
        var root = publicDoc.RootElement;
        string[] forbiddenConfigKeys =
        [
            "codexBar", "opencode", wbCamel, "claude", "codex", "cursor", "grokBot",
            "gemini", "cline", "commandCode", "vibe", "pi", "gentleShell", "antigravity",
            "hermes", "zcode", "minimaxCode", "ollama", "zai", "minimax",
            "cursorCloudAgentsEnabled", "grokBotEnabled",
        ];
        foreach (var key in forbiddenConfigKeys)
            Assert.False(root.TryGetProperty(key, out _), $"Unexpected property '{key}' in /api/config response");

        var repoRoot = RepoRoot();
        var widgetsJson = File.ReadAllText(Path.Combine(repoRoot, "agent", "PhoneBox.Agent", "widgets.json"));
        using var widgetsDoc = JsonDocument.Parse(widgetsJson);
        var widgetTypes = widgetsDoc.RootElement.EnumerateArray().Select(w => w.GetProperty("type").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("quotas", widgetTypes);
        Assert.DoesNotContain("codexbar", widgetTypes);
        Assert.DoesNotContain("quotaring", widgetTypes);
        Assert.DoesNotContain("sessions", widgetTypes);
        Assert.DoesNotContain("hermes-office", widgetTypes);

        var templatesJson = File.ReadAllText(Path.Combine(repoRoot, "agent", "PhoneBox.Agent", "templates.json"));
        using var templatesDoc = JsonDocument.Parse(templatesJson);
        var templateIds = templatesDoc.RootElement.EnumerateArray().Select(t => t.GetProperty("id").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ai", templateIds);
        Assert.DoesNotContain("codexbar", templateIds);
        Assert.DoesNotContain("work", templateIds);
        Assert.DoesNotContain("hermes", templateIds);

        var settingsHtml = File.ReadAllText(Path.Combine(repoRoot, "agent", "PhoneBox.Agent", "settings.html"));
        Assert.DoesNotContain("cursorHookBtn", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("claudeHookBtn", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("codexHookBtn", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("data-bind=\"cursor.cloudAgentsEnabled\"", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("data-bind=\"grokBot.enabled\"", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("session-waiting", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("session-busy", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("quota-above", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Claude needs me", settingsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain($"locale-{wbLower}.js", settingsHtml, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(repoRoot, "android", "app", "src", "main", "assets", "www", $"locale-{wbLower}.js")));
        Assert.False(File.Exists(Path.Combine(repoRoot, "docs", $"{wbPascal.ToUpperInvariant()}.md")));
    }

    [Theory]
    [InlineData("config.default.macos.json")]
    [InlineData("config.default.json")]
    [InlineData("config.default.linux.json")]
    public void EmbeddedDefaultConfigsDisableInternetWeatherAndPingAndOmitRemovedSections(string resourceName)
    {
        const string wbCamel = "work" + "Buddy";
        using var stream = typeof(AgentConfig).Assembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        using var doc = JsonDocument.Parse(stream!, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var root = doc.RootElement;
        Assert.False(root.GetProperty("enableOptionalInternetFeatures").GetBoolean());
        Assert.False(root.GetProperty("weather").GetProperty("enabled").GetBoolean());
        Assert.Equal("", root.GetProperty("ping").GetProperty("host").GetString());
        Assert.False(root.TryGetProperty("claude", out _));
        Assert.False(root.TryGetProperty("codexBar", out _));
        Assert.False(root.TryGetProperty(wbCamel, out _));
        Assert.False(root.TryGetProperty("opencode", out _));
        Assert.False(root.TryGetProperty("pi", out _));
        Assert.False(root.TryGetProperty("gentleShell", out _));
        Assert.False(root.TryGetProperty("antigravity", out _));
        Assert.False(root.TryGetProperty("vibe", out _));
        Assert.False(root.TryGetProperty("cursor", out _));
        Assert.False(root.TryGetProperty("grokBot", out _));
    }

    // =========================================================================
    // B3: Structural Semantic Architectural Analyzer (Roslyn SemanticModel + IL Bytecode)
    // =========================================================================

    private static readonly HashSet<string> ForbiddenNetworkTypesOutsideNetworkGuard = new(StringComparer.Ordinal)
    {
        "System.Net.Http.HttpClient",
        "System.Net.Http.SocketsHttpHandler",
        "System.Net.Http.HttpClientHandler",
        "System.Net.Http.HttpMessageInvoker",
        "System.Net.WebClient",
        "System.Net.WebRequest",
        "System.Net.HttpWebRequest",
        "System.Net.FtpWebRequest",
        "System.Net.FileWebRequest",
        "System.Net.WebSockets.ClientWebSocket",
        "System.Net.Sockets.Socket",
        "System.Net.Sockets.UdpClient",
        "System.Net.Sockets.TcpClient",
        "System.Net.Sockets.TcpListener",
        "System.Net.Sockets.NetworkStream",
        "System.Net.NetworkInformation.Ping",
        "System.Net.Mail.SmtpClient",
        "System.Net.Dns",
        "System.Net.Quic.QuicConnection",
        "System.Net.Quic.QuicListener",
    };

    private static readonly HashSet<string> ForbiddenReflectionMethodsOnType = new(StringComparer.Ordinal)
    {
        "GetType",
        "GetTypeFromProgID",
        "GetTypeFromCLSID",
        "GetMethod",
        "GetMethods",
        "GetConstructor",
        "GetConstructors",
        "GetProperty",
        "GetProperties",
        "GetField",
        "GetFields",
        "GetMember",
        "GetMembers",
        "InvokeMember",
    };

    private static readonly Lazy<MetadataReference[]> CachedReferences = new(() =>
    {
        _ = typeof(HttpClient).Assembly;
        _ = typeof(SocketsHttpHandler).Assembly;
        _ = typeof(ClientWebSocket).Assembly;
        _ = typeof(Socket).Assembly;
        _ = typeof(Dns).Assembly;
        _ = typeof(WebRequest).Assembly;
        _ = typeof(HttpWebRequest).Assembly;
        _ = typeof(WebClient).Assembly;
        _ = typeof(Ping).Assembly;
        _ = typeof(SmtpClient).Assembly;
        _ = typeof(Process).Assembly;
        _ = typeof(NetworkGuard).Assembly;
        _ = typeof(System.Linq.Expressions.Expression).Assembly;
        _ = typeof(System.Runtime.Serialization.FormatterServices).Assembly;

        return AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location) && File.Exists(a.Location))
            .Select(a => a.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(loc => (MetadataReference)MetadataReference.CreateFromFile(loc))
            .ToArray();
    });

    private static readonly Regex DisallowedMediaUrlRegex = new(
        @"\b(?:https?|rtsps?|rtmps?|udp|tcp)://(?!127\.0\.0\.1:[0-9]{1,5}\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static (List<string> Violations, CSharpCompilation Compilation) AnalyzeSourcesWithRoslyn(
        IEnumerable<(string FilePath, string SourceText)> files)
    {
        var syntaxTrees = files
            .Select(f => CSharpSyntaxTree.ParseText(f.SourceText, path: f.FilePath))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "PhoneBoxSemanticArchCheck",
            syntaxTrees,
            CachedReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var violations = new List<string>();

        foreach (var tree in syntaxTrees)
        {
            var fileName = Path.GetFileName(tree.FilePath);
            var isNetworkGuard = string.Equals(fileName, "NetworkGuard.cs", StringComparison.Ordinal);
            var isToolProcess = string.Equals(fileName, "ToolProcess.cs", StringComparison.Ordinal);
            var isUserCommandProcess = string.Equals(fileName, "UserCommandProcess.cs", StringComparison.Ordinal);
            var isUserCommandGate = string.Equals(fileName, "UserCommandGate.cs", StringComparison.Ordinal);
            var isControlDeckIntegrations = string.Equals(fileName, "ControlDeck.Integrations.cs", StringComparison.Ordinal);
            var isAppCatalog = string.Equals(fileName, "AppCatalog.cs", StringComparison.Ordinal);
            var isAllowedProcessLauncher = isNetworkGuard || isToolProcess || isUserCommandProcess;

            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();

            // 1. Check all explicit `new T(...)` and target-typed `new(...)` object creations via SemanticModel
            foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                var typeInfo = model.GetTypeInfo(creation);
                var typeSym = typeInfo.Type
                    ?? typeInfo.ConvertedType
                    ?? (model.GetSymbolInfo(creation).Symbol as IMethodSymbol)?.ContainingType;
                var typeName = typeSym?.ToDisplayString();
                if (typeName is null) continue;

                if (!isNetworkGuard && (ForbiddenNetworkTypesOutsideNetworkGuard.Contains(typeName)
                                        || typeName.StartsWith("System.Net.Quic.", StringComparison.Ordinal)))
                {
                    var line = creation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden instantiation of network type '{typeName}' outside NetworkGuard.cs");
                }

                if (!isAllowedProcessLauncher && typeName == "System.Diagnostics.ProcessStartInfo")
                {
                    var line = creation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden instantiation of 'System.Diagnostics.ProcessStartInfo' outside NetworkGuard/ToolProcess/UserCommandProcess");
                }
            }

            // 2. Check all method invocations AND method-group / delegate references (m10-2)
            foreach (var expr in root.DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (expr is not InvocationExpressionSyntax
                    && expr is not IdentifierNameSyntax
                    && expr is not MemberAccessExpressionSyntax)
                {
                    continue;
                }

                // Avoid double-reporting an InvocationExpression's target or a MemberAccessExpression's SimpleName child
                if (expr is not InvocationExpressionSyntax)
                {
                    if (expr.Parent is InvocationExpressionSyntax parentInv && ReferenceEquals(parentInv.Expression, expr))
                        continue;
                    if (expr is IdentifierNameSyntax && expr.Parent is MemberAccessExpressionSyntax parentMem && ReferenceEquals(parentMem.Name, expr))
                        continue;
                }

                var symInfo = model.GetSymbolInfo(expr);
                var methodSym = (symInfo.Symbol ?? symInfo.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
                var containingType = methodSym?.ContainingType?.ToDisplayString();
                var methodName = methodSym?.Name;

                if (containingType is null || methodName is null) continue;

                // B3.1: Process.Start banned outside NetworkGuard.cs, ToolProcess.cs, and UserCommandProcess.cs
                if (!isAllowedProcessLauncher && containingType == "System.Diagnostics.Process" && methodName == "Start")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call/reference to 'System.Diagnostics.Process.Start' outside NetworkGuard/ToolProcess/UserCommandProcess");
                }

                // m8-4 + m10-2: UserCommandProcess may ONLY be called or referenced inside UserCommandGate.cs
                if (!isUserCommandGate && containingType == "PhoneBox.Agent.UserCommandProcess")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call/reference to 'PhoneBox.Agent.UserCommandProcess.{methodName}' outside UserCommandGate.cs");
                }

                // Test gate helpers on UserCommandGate must never be called in production files outside UserCommandGate.cs
                if (!isUserCommandGate && containingType == "PhoneBox.Agent.UserCommandGate"
                    && methodName is "CreateTestApprovedGate" or "WithTestApprovedGate" or "StartLocalDesktopAction" or "IssueConfirmationLease")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call/reference to 'PhoneBox.Agent.UserCommandGate.{methodName}' in production");
                }

                // m9-2 + B10-1 + m10-2: ActionConfirmations.Arm (challenge/lease issuance, including delegate/method-group reference)
                // may ONLY be called from the HTTP phone-challenge entrypoints (Program.cs, ControlDeck.ShortcutAction,
                // ControlDeck.Workflow, ControlTasks.Start) and never from internal callers to self-approve.
                if (containingType == "PhoneBox.Agent.ActionConfirmations" && methodName == "Arm")
                {
                    var enclosingMethod = expr.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
                    var isProgramHttpChallenge = string.Equals(fileName, "Program.cs", StringComparison.Ordinal)
                                                 && enclosingMethod is "KillProcessForPhone" or "RunShortcutForPhone" or "RunCommandWidgetForPhoneAsync" or null;
                    var isDeckPhoneChallenge = (string.Equals(fileName, "ControlDeck.cs", StringComparison.Ordinal) && enclosingMethod is "ShortcutAction" or "HandlePowerControlAsync")
                                               || (string.Equals(fileName, "ControlDeck.Integrations.cs", StringComparison.Ordinal) && enclosingMethod is "Workflow" or "ServiceAction")
                                               || (string.Equals(fileName, "ControlDeck.Tasks.cs", StringComparison.Ordinal) && enclosingMethod == "Start");
                    if (!isProgramHttpChallenge && !isDeckPhoneChallenge || expr is not InvocationExpressionSyntax)
                    {
                        var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{tree.FilePath}:{line}: Forbidden call/reference to 'PhoneBox.Agent.ActionConfirmations.Arm' outside authorized HTTP challenge endpoints");
                    }
                }

                // m8-2 + B10-1: AppCatalog.Launch and ControlDeck.Workflow must never invoke ToolProcess.CreateLocalStartInfo / StartLocalProcess / RunAsync;
                // in ControlDeck.Integrations.cs (RouteAudio), ToolProcess is allowed ONLY with fixed system arguments (never config or phone/action arguments).
                if (containingType == "PhoneBox.Agent.ToolProcess"
                    && methodName is "CreateLocalStartInfo" or "StartLocalProcess" or "RunAsync")
                {
                    var enclosingMethodSyntax = expr.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                    var enclosingPropSyntax = expr.Ancestors().OfType<PropertyDeclarationSyntax>().FirstOrDefault();
                    var enclosingMethod = enclosingMethodSyntax?.Identifier.ValueText ?? enclosingPropSyntax?.Identifier.ValueText;
                    if (isAppCatalog && enclosingMethod == "Launch")
                    {
                        var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'PhoneBox.Agent.ToolProcess.{methodName}' in {fileName} ({enclosingMethod})");
                    }
                    else if (isControlDeckIntegrations)
                    {
                        var isAllowedRouteAudioFixed = enclosingMethod is "RouteAudio" or "CreateWindowsFixedRouteAudioStartInfo" or "RunSystemAudioRouteToolAsync"
                            && expr is InvocationExpressionSyntax toolInv
                            && !toolInv.ArgumentList.ToString().Contains("_config", StringComparison.Ordinal)
                            && !toolInv.ArgumentList.ToString().Contains("action", StringComparison.Ordinal)
                            && !toolInv.ArgumentList.ToString().Contains("MixerExecutable", StringComparison.Ordinal)
                            && (enclosingMethodSyntax is null || !enclosingMethodSyntax.ToString().Contains("MixerExecutable", StringComparison.Ordinal));
                        if (!isAllowedRouteAudioFixed)
                        {
                            var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                            violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'PhoneBox.Agent.ToolProcess.{methodName}' with non-fixed or config/phone args in {fileName} ({enclosingMethod})");
                        }
                    }
                }

                // B3.1b + m8-1: Guarded media launcher must never receive a non-loopback network URL (including via local variable or const data-flow)
                if (expr is InvocationExpressionSyntax invocation
                    && containingType == "PhoneBox.Agent.NetworkGuard"
                    && methodName is "CreateGuardedMediaStartInfo" or "StartGuardedMediaProcess")
                {
                    foreach (var arg in invocation.ArgumentList.Arguments)
                    {
                        if (ContainsDisallowedMediaUrlViaSemanticDataFlow(root, model, arg.Expression))
                        {
                            var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                            violations.Add($"{tree.FilePath}:{line}: Non-loopback URL passed to 'NetworkGuard.{methodName}'");
                        }
                    }
                }

                // B3.2: Activator, Type reflection, MethodBase.Invoke, Expression.New/Lambda/Call, AppDomain.CreateInstance*, Assembly.GetType/CreateInstance, Module.GetType, RuntimeHelpers/FormatterServices.GetUninitializedObject banned across ALL production files
                if (containingType == "System.Activator" && methodName.StartsWith("CreateInstance", StringComparison.Ordinal))
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'System.Activator.{methodName}'");
                }
                else if (containingType == "System.Type" && ForbiddenReflectionMethodsOnType.Contains(methodName))
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden reflection call 'System.Type.{methodName}'");
                }
                else if (containingType is "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" or "System.Reflection.ConstructorInfo"
                         && methodName == "Invoke")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden reflection invocation '{containingType}.Invoke'");
                }
                else if (containingType == "System.Linq.Expressions.Expression"
                         && methodName is "New" or "Call" or "Lambda" or "Invoke")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden expression-tree call 'System.Linq.Expressions.Expression.{methodName}'");
                }
                else if (containingType == "System.AppDomain"
                         && methodName.StartsWith("CreateInstance", StringComparison.Ordinal))
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'System.AppDomain.{methodName}'");
                }
                else if (containingType == "System.Reflection.Assembly"
                         && methodName is "GetType" or "CreateInstance")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'System.Reflection.Assembly.{methodName}'");
                }
                else if (containingType == "System.Reflection.Module"
                         && methodName == "GetType")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'System.Reflection.Module.{methodName}'");
                }
                else if (containingType is "System.Runtime.CompilerServices.RuntimeHelpers" or "System.Runtime.Serialization.FormatterServices"
                         && methodName == "GetUninitializedObject")
                {
                    var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{tree.FilePath}:{line}: Forbidden call to '{containingType}.GetUninitializedObject'");
                }

                // B3.3: Network/DNS/WebRequest static/instance calls banned outside NetworkGuard.cs
                if (!isNetworkGuard)
                {
                    if (containingType == "System.Net.Dns")
                    {
                        var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{tree.FilePath}:{line}: Forbidden call to 'System.Net.Dns.{methodName}' outside NetworkGuard.cs");
                    }
                    else if (containingType is "System.Net.WebRequest" or "System.Net.HttpWebRequest" or "System.Net.FtpWebRequest" or "System.Net.FileWebRequest"
                             && methodName.StartsWith("Create", StringComparison.Ordinal))
                    {
                        var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{tree.FilePath}:{line}: Forbidden call to '{containingType}.{methodName}' outside NetworkGuard.cs");
                    }
                    else if (containingType.StartsWith("System.Net.Quic.", StringComparison.Ordinal))
                    {
                        var line = expr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{tree.FilePath}:{line}: Forbidden call to '{containingType}.{methodName}' outside NetworkGuard.cs");
                    }
                }
            }
        }

        return (violations, compilation);
    }

    private static bool ContainsDisallowedMediaUrlViaSemanticDataFlow(
        SyntaxNode root,
        SemanticModel model,
        ExpressionSyntax expr,
        int depth = 0)
    {
        if (depth > 4) return false;

        var constVal = model.GetConstantValue(expr);
        var textToCheck = constVal.HasValue && constVal.Value is string s ? s : expr.ToString();
        if (DisallowedMediaUrlRegex.IsMatch(textToCheck))
            return true;

        foreach (var node in expr.DescendantNodesAndSelf().OfType<ExpressionSyntax>())
        {
            var nodeConst = model.GetConstantValue(node);
            if (nodeConst.HasValue && nodeConst.Value is string ns && DisallowedMediaUrlRegex.IsMatch(ns))
                return true;

            if (node is IdentifierNameSyntax id)
            {
                var sym = model.GetSymbolInfo(id).Symbol;
                if (sym is ILocalSymbol or IFieldSymbol or IPropertySymbol or IParameterSymbol)
                {
                    foreach (var declRef in sym.DeclaringSyntaxReferences)
                    {
                        var declSyntax = declRef.GetSyntax();
                        ExpressionSyntax? initExpr = declSyntax switch
                        {
                            VariableDeclaratorSyntax v => v.Initializer?.Value,
                            ParameterSyntax p => p.Default?.Value,
                            PropertyDeclarationSyntax prop => prop.Initializer?.Value ?? prop.ExpressionBody?.Expression,
                            _ => null,
                        };
                        if (initExpr is not null && ContainsDisallowedMediaUrlViaSemanticDataFlow(root, model, initExpr, depth + 1))
                            return true;
                    }

                    foreach (var assign in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                    {
                        var leftSym = model.GetSymbolInfo(assign.Left).Symbol;
                        if (SymbolEqualityComparer.Default.Equals(leftSym, sym)
                            && ContainsDisallowedMediaUrlViaSemanticDataFlow(root, model, assign.Right, depth + 1))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
    private static readonly OpCode[] TwoByteOpCodes = new OpCode[256];

    static ForkSecurityAndLicensesTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode op)
            {
                var val = (ushort)op.Value;
                if (val < 0x100) SingleByteOpCodes[val] = op;
                else if ((val & 0xFF00) == 0xFE00) TwoByteOpCodes[val & 0xFF] = op;
            }
        }
    }

    internal static List<string> AnalyzeCompiledAssemblyIl(Assembly assembly)
    {
        var violations = new List<string>();
        var module = assembly.ManifestModule;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in assembly.GetTypes())
        {
            var rootType = type;
            while (rootType.DeclaringType is not null)
                rootType = rootType.DeclaringType;

            var isNetworkGuard = rootType.FullName == "PhoneBox.Agent.NetworkGuard";
            var isToolProcess = rootType.FullName == "PhoneBox.Agent.ToolProcess";
            var isUserCommandProcess = rootType.FullName == "PhoneBox.Agent.UserCommandProcess";
            var isUserCommandGate = rootType.FullName == "PhoneBox.Agent.UserCommandGate";
            var isAppCatalog = rootType.FullName == "PhoneBox.Agent.AppCatalog";
            var isAllowedProcessLauncher = isNetworkGuard || isToolProcess || isUserCommandProcess;

            var methods = type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags));
            foreach (var method in methods)
            {
                MethodBody? body;
                try { body = method.GetMethodBody(); }
                catch { continue; }
                if (body?.GetILAsByteArray() is not { Length: > 0 } il) continue;

                var i = 0;
                while (i < il.Length)
                {
                    var b = il[i++];
                    var op = b == 0xFE && i < il.Length ? TwoByteOpCodes[il[i++]] : SingleByteOpCodes[b];
                    if (op.OperandType is OperandType.InlineMethod or OperandType.InlineTok && i + 4 <= il.Length)
                    {
                        var token = BitConverter.ToInt32(il, i);
                        i += 4;
                        if (op == OpCodes.Newobj || op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn)
                        {
                            try
                            {
                                var target = module.ResolveMethod(token, type.IsGenericType ? type.GetGenericArguments() : null, method.IsGenericMethod ? method.GetGenericArguments() : null);
                                var declType = target?.DeclaringType?.FullName;
                                var targetName = target?.Name;
                                if (declType is null || targetName is null) continue;

                                if (op == OpCodes.Newobj)
                                {
                                    if (!isNetworkGuard && (ForbiddenNetworkTypesOutsideNetworkGuard.Contains(declType)
                                                            || declType.StartsWith("System.Net.Quic.", StringComparison.Ordinal)))
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: newobj {declType}");
                                    }
                                    if (!isAllowedProcessLauncher && declType == "System.Diagnostics.ProcessStartInfo")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: newobj {declType}");
                                    }
                                }
                                else
                                {
                                    var isFnPtr = op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn;
                                    if (!isAllowedProcessLauncher && declType == "System.Diagnostics.Process" && targetName == "Start")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.Start");
                                    }
                                    // m8-4 + m10-2: UserCommandProcess may ONLY be called inside UserCommandGate (and never via ldftn outside UserCommandGate)
                                    if (!isUserCommandGate && declType == "PhoneBox.Agent.UserCommandProcess")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call/ldftn {declType}.{targetName} outside UserCommandGate");
                                    }
                                    if (!isUserCommandGate && declType == "PhoneBox.Agent.UserCommandGate"
                                        && targetName is "CreateTestApprovedGate" or "WithTestApprovedGate" or "StartLocalDesktopAction" or "IssueConfirmationLease")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call/ldftn {declType}.{targetName} in production");
                                    }
                                    // m9-2 + B10-1 + m10-2 + B-INT-1: ActionConfirmations.Arm may ONLY be called from authorized HTTP challenge endpoints (and never via ldftn/ldvirtftn)
                                    if (declType == "PhoneBox.Agent.ActionConfirmations" && targetName == "Arm")
                                    {
                                        var contextName = $"{type.FullName}.{method.Name}";
                                        var allowedArmCaller = !isFnPtr && (
                                            (rootType.FullName is "Program" or "PhoneBox.Agent.Program")
                                            || (rootType.FullName == "PhoneBox.Agent.ControlDeck"
                                                && (contextName.Contains("ShortcutAction", StringComparison.Ordinal)
                                                    || contextName.Contains("HandlePowerControlAsync", StringComparison.Ordinal)
                                                    || contextName.Contains("Workflow", StringComparison.Ordinal)
                                                    || contextName.Contains("ServiceAction", StringComparison.Ordinal)))
                                            || (rootType.FullName == "PhoneBox.Agent.ControlTasks" && contextName.Contains("Start", StringComparison.Ordinal)));
                                        if (!allowedArmCaller)
                                        {
                                            violations.Add($"IL {type.FullName}.{method.Name}: call/ldftn {declType}.Arm outside authorized HTTP challenge endpoints");
                                        }
                                    }
                                    // m8-2 + B10-1: AppCatalog.Launch and ControlDeck.Workflow must never invoke ToolProcess.CreateLocalStartInfo / StartLocalProcess / RunAsync
                                    if (declType == "PhoneBox.Agent.ToolProcess"
                                        && targetName is "CreateLocalStartInfo" or "StartLocalProcess" or "RunAsync"
                                        && ((isAppCatalog && method.Name.Contains("Launch", StringComparison.Ordinal))
                                            || (rootType.FullName == "PhoneBox.Agent.ControlDeck" && method.Name.Contains("Workflow", StringComparison.Ordinal))))
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType == "System.Activator" && targetName.StartsWith("CreateInstance", StringComparison.Ordinal))
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType == "System.Type" && ForbiddenReflectionMethodsOnType.Contains(targetName))
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType is "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" or "System.Reflection.ConstructorInfo"
                                        && targetName == "Invoke")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.Invoke");
                                    }
                                    if (declType == "System.Linq.Expressions.Expression"
                                        && targetName is "New" or "Call" or "Lambda" or "Invoke")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType == "System.AppDomain"
                                        && targetName.StartsWith("CreateInstance", StringComparison.Ordinal))
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType == "System.Reflection.Assembly"
                                        && targetName is "GetType" or "CreateInstance")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType == "System.Reflection.Module"
                                        && targetName == "GetType")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                    if (declType is "System.Runtime.CompilerServices.RuntimeHelpers" or "System.Runtime.Serialization.FormatterServices"
                                        && targetName == "GetUninitializedObject")
                                    {
                                        violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.GetUninitializedObject");
                                    }
                                    if (!isNetworkGuard)
                                    {
                                        if (declType == "System.Net.Dns")
                                            violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                        else if (declType is "System.Net.WebRequest" or "System.Net.HttpWebRequest" or "System.Net.FtpWebRequest" or "System.Net.FileWebRequest"
                                                 && targetName.StartsWith("Create", StringComparison.Ordinal))
                                            violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                        else if (declType.StartsWith("System.Net.Quic.", StringComparison.Ordinal))
                                            violations.Add($"IL {type.FullName}.{method.Name}: call {declType}.{targetName}");
                                    }
                                }
                            }
                            catch { }
                        }
                        continue;
                    }

                    i += op.OperandType switch
                    {
                        OperandType.InlineNone => 0,
                        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                        OperandType.InlineVar => 2,
                        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineSig or OperandType.InlineString or OperandType.InlineType or OperandType.ShortInlineR => 4,
                        OperandType.InlineI8 or OperandType.InlineR => 8,
                        OperandType.InlineSwitch => 4 + (i + 4 <= il.Length ? BitConverter.ToInt32(il, i) * 4 : 0),
                        _ => 0,
                    };
                }
            }
        }

        return violations;
    }

    [Fact]
    public void B3_SemanticArchitecturalScan_RoslynAndIl_EnforcesStructuralBanAndDetectsAll22BypassForms()
    {
        var agentDir = Path.Combine(RepoRoot(), "agent", "PhoneBox.Agent");
        var csFiles = Directory.GetFiles(agentDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (FilePath: Path.GetRelativePath(agentDir, f), SourceText: File.ReadAllText(f)))
            .ToArray();
        Assert.NotEmpty(csFiles);

        // 1. Semantic Roslyn inspection of all production .cs files -> 0 violations
        var (prodViolations, _) = AnalyzeSourcesWithRoslyn(csFiles);
        Assert.True(prodViolations.Count == 0, "Semantic Roslyn violations found in production:\n" + string.Join("\n", prodViolations));

        // 2. IL bytecode inspection of the compiled PhoneBox.Agent assembly -> 0 violations
        var ilViolations = AnalyzeCompiledAssemblyIl(typeof(NetworkGuard).Assembly);
        Assert.True(ilViolations.Count == 0, "Compiled IL violations found in production:\n" + string.Join("\n", ilViolations));

        // 3. Runtime guard verification on NetworkGuard.CreateGuardedMediaStartInfo and ToolProcess.ValidateLocalSystemProcessStartInfo
        var varUrl = "rtsp://198.18.99.1:554/live";
        Assert.Throws<NetworkGuard.NotLocalException>(() =>
            NetworkGuard.CreateGuardedMediaStartInfo("ffmpeg", ["-i", varUrl]));
        Assert.Throws<NetworkGuard.NotLocalException>(() =>
            NetworkGuard.CreateGuardedMediaStartInfo("ffplay", ["-i", "http://192.168.1.10:8000/live.mp3"]));
        Assert.Throws<NetworkGuard.NotLocalException>(() =>
            ToolProcess.ValidateLocalSystemProcessStartInfo(ToolProcess.CreateLocalStartInfo("ffmpeg", $"-i {varUrl}")));
        Assert.Throws<NetworkGuard.NotLocalException>(() =>
            ToolProcess.ValidateLocalSystemProcessStartInfo(ToolProcess.CreateLocalStartInfo("curl", "https://example.com")));

        // 4. Mandatory negative test cases (all 15 previous + all 7 new QA bypass forms = 23 cases):
        // Verify BOTH the Roslyn semantic analyzer AND the compiled IL analyzer fail on every single one!
        (string Snippet, string ExpectedSubstring)[] bypassSamples =
        [
            // Previous forms (explicit & target-typed new(), WebRequest, Dns, Process.Start)
            ("using System.Net.Http; public class Bad { public void M() { HttpClient c = new(); } }", "System.Net.Http.HttpClient"),
            ("using System.Net.Http; public class Bad { public HttpClient F => new(); }", "System.Net.Http.HttpClient"),
            ("using System.Net.Http; public class Bad { public void M() { SocketsHttpHandler h = new(); } }", "System.Net.Http.SocketsHttpHandler"),
            ("using System.Net.Http; public class Bad { public void M() { HttpClientHandler h = new(); } }", "System.Net.Http.HttpClientHandler"),
            ("using System.Net.Http; public class Bad { public void M() { HttpMessageInvoker inv = new(new SocketsHttpHandler()); } }", "System.Net.Http.HttpMessageInvoker"),
            ("using System.Net; public class Bad { public void M() { WebClient wc = new(); } }", "System.Net.WebClient"),
            ("using System.Net.WebSockets; public class Bad { public void M() { ClientWebSocket w = new(); } }", "System.Net.WebSockets.ClientWebSocket"),
            ("using System.Net.Sockets; public class Bad { public void M() { TcpClient t = new(); } }", "System.Net.Sockets.TcpClient"),
            ("using System.Net.Sockets; public class Bad { public void M() { UdpClient u = new(); } }", "System.Net.Sockets.UdpClient"),
            ("using System.Net.Sockets; public class Bad { public void M() { Socket s = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); } }", "System.Net.Sockets.Socket"),
            ("using System.Net.Sockets; using System.Net; public class Bad { public void M() { TcpListener l = new(IPAddress.Loopback, 0); } }", "System.Net.Sockets.TcpListener"),
            ("using System.Net; public class Bad { public void M() { _ = WebRequest.Create(\"http://192.168.1.10/\"); } }", "WebRequest.Create"),
            ("using System.Net; public class Bad { public void M() { _ = WebRequest.CreateHttp(\"http://192.168.1.10/\"); } }", "WebRequest.CreateHttp"),
            ("using System.Net; public class Bad { public void M() { _ = HttpWebRequest.Create(\"http://192.168.1.10/\"); } }", "WebRequest.Create"),
            ("using System.Net; public class Bad { public void M() { _ = Dns.GetHostAddressesAsync(\"nas.lan\"); } }", "System.Net.Dns.GetHostAddressesAsync"),
            // The 7 new QA 6 bypass forms (B3)
            ("using System; using System.Net.Http; public class Bad { public void M() { _ = Activator.CreateInstance(typeof(HttpClient)); } }", "System.Activator.CreateInstance"),
            ("using System; using System.Net.Http; public class Bad { public void M() { _ = Activator.CreateInstance<HttpClient>(); } }", "System.Activator.CreateInstance"),
            ("using System; public class Bad { public void M() { _ = Type.GetType(\"System.Net.Http.HttpClient\"); } }", "System.Type.GetType"),
            ("using System.Net; public class Bad { public void M() { _ = typeof(Dns).GetMethod(\"GetHostAddresses\")!.Invoke(null, new object[] { \"example.com\" }); } }", "GetMethod"),
            ("using System.Net.NetworkInformation; public class Bad { public void M() { Ping p = new(); } }", "System.Net.NetworkInformation.Ping"),
            ("using System.Net.Mail; public class Bad { public void M() { SmtpClient s = new(); } }", "System.Net.Mail.SmtpClient"),
            ("using System.Diagnostics; public class Bad { public void M() { var u = \"rtsp://198.18.99.1:554/live\"; Process.Start(\"ffmpeg\", u); } }", "System.Diagnostics.Process.Start"),
            ("using System.Diagnostics; public class Bad { public void M() { var u = \"rtsp://198.18.99.1:554/live\"; ProcessStartInfo psi = new(\"ffmpeg\", u); } }", "System.Diagnostics.ProcessStartInfo"),
            // Additional reflection / expression-tree / uninitialized-object / AppDomain bypass forms (QA 7)
            ("using System; using System.Linq.Expressions; using System.Net.Http; public class Bad { public void M() { _ = Expression.New(typeof(HttpClient)); } }", "System.Linq.Expressions.Expression.New"),
            ("using System; using System.Linq.Expressions; using System.Net.Http; public class Bad { public void M() { _ = Expression.Lambda<Func<HttpClient>>(Expression.Constant(null, typeof(HttpClient))); } }", "System.Linq.Expressions.Expression.Lambda"),
            ("using System; public class Bad { public void M() { _ = AppDomain.CurrentDomain.CreateInstanceAndUnwrap(\"System.Net.Http\", \"System.Net.Http.HttpClient\"); } }", "System.AppDomain.CreateInstanceAndUnwrap"),
            ("using System; using System.Reflection; public class Bad { public void M() { _ = typeof(object).Assembly.GetType(\"System.Net.Http.HttpClient\"); } }", "System.Reflection.Assembly.GetType"),
            ("using System; using System.Reflection; public class Bad { public void M() { _ = typeof(object).Assembly.CreateInstance(\"System.Net.Http.HttpClient\"); } }", "System.Reflection.Assembly.CreateInstance"),
            ("using System; using System.Runtime.CompilerServices; using System.Net.Http; public class Bad { public void M() { _ = RuntimeHelpers.GetUninitializedObject(typeof(HttpClient)); } }", "System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject"),
            ("using System; using System.Runtime.Serialization; using System.Net.Http; public class Bad { public void M() { _ = FormatterServices.GetUninitializedObject(typeof(HttpClient)); } }", "System.Runtime.Serialization.FormatterServices.GetUninitializedObject"),
        ];

        foreach (var (snippet, expected) in bypassSamples)
        {
            var (roslynViolations, sampleCompilation) = AnalyzeSourcesWithRoslyn([("BadBypass.cs", snippet)]);
            Assert.True(roslynViolations.Count > 0, $"Expected Roslyn analyzer to reject snippet: {snippet}");
            Assert.Contains(roslynViolations, v => v.Contains(expected, StringComparison.Ordinal));

            using var peStream = new MemoryStream();
            var emitResult = sampleCompilation.Emit(peStream);
            Assert.True(emitResult.Success, $"Snippet failed to compile: {snippet}\n" + string.Join("\n", emitResult.Diagnostics));
            var sampleAsm = Assembly.Load(peStream.ToArray());
            var sampleIlViolations = AnalyzeCompiledAssemblyIl(sampleAsm);
            Assert.True(sampleIlViolations.Count > 0, $"Expected IL analyzer to reject compiled snippet: {snippet}");
            Assert.Contains(sampleIlViolations, v => v.Contains(expected, StringComparison.Ordinal));
        }

        // m8-1 + m9-3: Verify Roslyn rejects passing a non-loopback URL to NetworkGuard.CreateGuardedMediaStartInfo / StartGuardedMediaProcess
        // (including via local variable or const intra-procedural data-flow).
        // Note (m9-3 — Accepted static-analysis boundary): Roslyn intra-procedural data-flow tracks constants, local variables,
        // fields/properties, and assignments within the syntax tree, while inter-procedural or dynamically computed runtime strings
        // are a known static-analysis boundary that is strictly mitigated and blocked at runtime by NetworkGuard.ValidateMediaProcessStartInfo.
        string[] nonLoopbackMediaSnippets =
        [
            "using PhoneBox.Agent; public class BadMedia1 { public void M() { _ = NetworkGuard.CreateGuardedMediaStartInfo(\"ffmpeg\", new[] { \"-i\", \"rtsp://192.168.1.50:554/stream\" }); } }",
            "using PhoneBox.Agent; public class BadMedia2 { public void M() { var u = \"rtsp://10.0.0.1/live\"; _ = NetworkGuard.CreateGuardedMediaStartInfo(\"ffmpeg\", [\"-i\", u]); } }",
            "using PhoneBox.Agent; public class BadMedia3 { public void M() { const string u = \"rtsp://10.0.0.1/live\"; _ = NetworkGuard.CreateGuardedMediaStartInfo(\"ffmpeg\", new[] { \"-i\", u }); } }",
            "using PhoneBox.Agent; public class BadMedia4 { public void M() { var u = \"rtsp://10.0.0.1/live\"; var psi = NetworkGuard.CreateGuardedMediaStartInfo(\"ffmpeg\", [\"-i\", u]); _ = NetworkGuard.StartGuardedMediaProcess(psi); } }",
        ];
        foreach (var badMedia in nonLoopbackMediaSnippets)
        {
            var (mediaRoslynViolations, _) = AnalyzeSourcesWithRoslyn([("BadMedia.cs", badMedia)]);
            Assert.Contains(mediaRoslynViolations, v => v.Contains("Non-loopback URL passed to 'NetworkGuard.", StringComparison.Ordinal));
        }

        // m8-4 + m9-2 + m10-2: Verify UserCommandGate has no bypass method (StartLocalDesktopAction or IssueConfirmationLease)
        // and no alreadyConsumedByCaller parameter on ExecuteApproved
        Assert.Null(typeof(UserCommandGate).GetMethod("StartLocalDesktopAction", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
        Assert.Null(typeof(UserCommandGate).GetMethod("IssueConfirmationLease", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
        var execApprovedMethod = typeof(UserCommandGate).GetMethod("ExecuteApproved", BindingFlags.Public | BindingFlags.Instance)!;
        Assert.DoesNotContain(execApprovedMethod.GetParameters(), p => p.Name == "alreadyConsumedByCaller");
        var ifaceExecApproved = typeof(IUserCommandGate).GetMethod("ExecuteApproved", BindingFlags.Public | BindingFlags.Instance)!;
        Assert.DoesNotContain(ifaceExecApproved.GetParameters(), p => p.Name == "alreadyConsumedByCaller");

        foreach (var (fileName, badCallerSnippet) in new[]
        {
            ("Shortcuts.cs", "namespace PhoneBox.Agent; public class ShortcutsBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"curl\")); } }"),
            ("CommandRunner.cs", "namespace PhoneBox.Agent; public class CommandRunnerBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"sh\")); } }"),
            ("AppCatalog.cs", "namespace PhoneBox.Agent; public class AppCatalogBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"gio\")); } }"),
            ("SteamLibrary.cs", "namespace PhoneBox.Agent; public class SteamBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"steam\")); } }"),
            ("OtherGames.cs", "namespace PhoneBox.Agent; public class OtherGamesBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"lutris\")); } }"),
            ("FeedMonitor.cs", "namespace PhoneBox.Agent; public class FeedBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"xdg-open\")); } }"),
            ("Tray.cs", "namespace PhoneBox.Agent; public class TrayBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"notepad.exe\")); } }"),
            ("MacMenuBar.cs", "namespace PhoneBox.Agent; public class MacMenuBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"/usr/bin/open\")); } }"),
            ("Program.cs", "namespace PhoneBox.Agent; public class ProgramBypass { public void M() { _ = UserCommandProcess.Start(UserCommandProcess.CreateStartInfo(\"http://127.0.0.1:8765\")); } }"),
            // m10-2: Delegate / method-group reference (ldftn) to UserCommandProcess.Start outside UserCommandGate.cs
            ("Shortcuts.cs", "using System; using System.Diagnostics; namespace PhoneBox.Agent; public class ShortcutsDelegateBypass { public Func<ProcessStartInfo, Process?> M() => UserCommandProcess.Start; }"),
        })
        {
            var (callerViolations, callerComp) = AnalyzeSourcesWithRoslyn([(fileName, badCallerSnippet)]);
            Assert.Contains(callerViolations, v => v.Contains("PhoneBox.Agent.UserCommandProcess", StringComparison.Ordinal));
            using var pe = new MemoryStream();
            Assert.True(callerComp.Emit(pe).Success);
            var callerIlViolations = AnalyzeCompiledAssemblyIl(Assembly.Load(pe.ToArray()));
            Assert.Contains(callerIlViolations, v => v.Contains("PhoneBox.Agent.UserCommandProcess", StringComparison.Ordinal));
        }

        // m9-2 + m10-2: Verify both Roslyn and IL reject calling OR referencing as delegate/method-group ActionConfirmations.Arm outside authorized HTTP challenge endpoints
        foreach (var (fileName, badArmSnippet) in new[]
        {
            ("Shortcuts.cs", "namespace PhoneBox.Agent; public class ShortcutsSelfArm { public string M() => ActionConfirmations.Shared.Arm(\"shortcut:x\", \"local\"); }"),
            ("CommandRunner.cs", "namespace PhoneBox.Agent; public class CommandRunnerSelfArm { public string M() => ActionConfirmations.Shared.Arm(\"widget:p/w\", \"local\"); }"),
            ("UserCommandGate.cs", "namespace PhoneBox.Agent; public class GateSelfArm { public string M() => ActionConfirmations.Shared.Arm(\"shortcut:x\", \"local\"); }"),
            ("AppCatalog.cs", "namespace PhoneBox.Agent; public class AppCatalogSelfArm { public string M() => ActionConfirmations.Shared.Arm(\"app:x\", \"local\"); }"),
            // m10-2: Delegate / method-group reference (ldftn) to ActionConfirmations.Arm
            ("Shortcuts.cs", "using System; namespace PhoneBox.Agent; public class ShortcutsDelegateArm { public Func<string, string?, string> M() => ActionConfirmations.Shared.Arm; }"),
        })
        {
            var (armViolations, armComp) = AnalyzeSourcesWithRoslyn([(fileName, badArmSnippet)]);
            Assert.Contains(armViolations, v => v.Contains("PhoneBox.Agent.ActionConfirmations.Arm", StringComparison.Ordinal));
            using var pe = new MemoryStream();
            Assert.True(armComp.Emit(pe).Success);
            var armIlViolations = AnalyzeCompiledAssemblyIl(Assembly.Load(pe.ToArray()));
            Assert.Contains(armIlViolations, v => v.Contains("PhoneBox.Agent.ActionConfirmations.Arm", StringComparison.Ordinal));
        }

        // m8-2 + B10-1: Verify both Roslyn and IL reject calling ToolProcess.CreateLocalStartInfo / StartLocalProcess in ControlDeck.Workflow or AppCatalog.Launch,
        // and Roslyn rejects passing config/action args to ToolProcess in ControlDeck.RouteAudio
        foreach (var (fileName, badToolSnippet) in new[]
        {
            ("ControlDeck.Integrations.cs", "namespace PhoneBox.Agent; public partial class ControlDeck { public void Workflow() { _ = ToolProcess.CreateLocalStartInfo(\"gh\"); } }"),
            ("AppCatalog.cs", "namespace PhoneBox.Agent; public partial class AppCatalog { internal static bool Launch(string[] cmd) { _ = ToolProcess.CreateLocalStartInfo(cmd[0]); return false; } }"),
        })
        {
            var (toolViolations, toolComp) = AnalyzeSourcesWithRoslyn([(fileName, badToolSnippet)]);
            Assert.Contains(toolViolations, v => v.Contains("PhoneBox.Agent.ToolProcess.CreateLocalStartInfo", StringComparison.Ordinal));
            using var pe = new MemoryStream();
            Assert.True(toolComp.Emit(pe).Success);
            var toolIlViolations = AnalyzeCompiledAssemblyIl(Assembly.Load(pe.ToArray()));
            Assert.Contains(toolIlViolations, v => v.Contains("PhoneBox.Agent.ToolProcess.CreateLocalStartInfo", StringComparison.Ordinal));
        }

        var (routeAudioConfigArgViolations, _) = AnalyzeSourcesWithRoslyn([
            ("ControlDeck.Integrations.cs", "namespace PhoneBox.Agent; public partial class ControlDeck { public void RouteAudio(DeckAction action) { _ = ToolProcess.CreateLocalStartInfo(action.Target); } }"),
        ]);
        Assert.Contains(routeAudioConfigArgViolations, v => v.Contains("PhoneBox.Agent.ToolProcess.CreateLocalStartInfo", StringComparison.Ordinal));
    }

    // =========================================================================
    // B-CAM Runtime Test: RTSP/RTSPS cameras blocked when public, and RtspLoopbackRelay blocks RTSP 302 / REDIRECT
    // =========================================================================

    [Fact]
    public async Task BCAM_Runtime_CamerasEnforceNetworkGuardBlockPublicAndRtspRelayBlocks302AndRedirectOnRtspAndRtsps()
    {
        var dnsQueries = new List<string>();
        var socketConnects = new List<IPEndPoint>();

        await NetworkGuard.WithTestHooksAsync(
            resolver: (host, _) =>
            {
                if (host == "cam-lan-ok.local")
                    return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
                return Task.FromResult<IPAddress[]>([IPAddress.Parse("198.18.99.1")]);
            },
            onDnsQuery: h => dnsQueries.Add(h),
            onSocketConnect: ep => socketConnects.Add(ep),
            action: async () =>
            {
                // 1. CameraFeeds with public domain (rtsp://cam-public.example:554/live), public IP (rtsp://198.18.99.1:554/live),
                // and .lan resolving to public IP (rtsp://cam-evil.lan:554/live) with Internet OFF -> 0 public DNS, 0 connects, 0 ffmpeg launches!
                foreach (var badCamUrl in new[] { "rtsp://cam-public.example:554/live", "rtsp://198.18.99.1:554/live", "rtsp://cam-evil.lan:554/live" })
                {
                    var cfgPath = Path.Combine(_dir, $"cam-{Guid.NewGuid():N}.json");
                    File.WriteAllText(cfgPath, $$$"""
                        {
                          "enableOptionalInternetFeatures": false,
                          "cameras": { "sources": [{ "id": "cam000001", "name": "Door", "url": "{{{badCamUrl}}}" }] },
                          "pages": [{ "id": "p", "title": "P", "enabled": true, "widgets": [{ "id": "w", "type": "camera", "x": 0, "y": 0, "w": 4, "h": 3, "options": { "camera": "cam000001" } }] }]
                        }
                        """);
                    var store = new ConfigStore(cfgPath);
                    var launched = 0;
                    using var feeds = new CameraFeeds(
                        store,
                        NullLogger<CameraFeeds>.Instance,
                        launch: (_, _, _) => { launched++; throw new InvalidOperationException("ffmpeg should not start"); },
                        now: () => 1_000_000,
                        findFfmpeg: () => "/usr/bin/ffmpeg",
                        timer: false);

                    var res = feeds.Frame(null, "p/w");
                    Assert.Equal(503, res.Status);
                    Assert.Equal("unreachable", res.State);
                    Assert.Equal(0, launched);

                    await Assert.ThrowsAsync<NetworkGuard.NotLocalException>(() =>
                        NetworkGuard.RtspLoopbackRelay.StartAsync(badCamUrl, allowInternet: false));
                }

                Assert.DoesNotContain("cam-public.example", dnsQueries);
                Assert.Empty(socketConnects);
            });

        // 2. Fake LAN RTSP server and RTSPS (TLS) server returning RTSP/1.0 302 Moved Temporarily or REDIRECT to rtsp://198.18.99.1:554/live
        using var rtspServer = NetworkGuard.CreateLoopbackTcpListener(0);
        rtspServer.Start();
        var rtspPort = ((IPEndPoint)rtspServer.LocalEndpoint).Port;

        using var rtspsServer = NetworkGuard.CreateLoopbackTcpListener(0);
        rtspsServer.Start();
        var rtspsPort = ((IPEndPoint)rtspsServer.LocalEndpoint).Port;

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var certReq = new CertificateRequest("CN=BambuCameraTest", ecdsa, HashAlgorithmName.SHA256);
        using var rawCert = certReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        using var tlsCert = X509CertificateLoader.LoadPkcs12(rawCert.Export(X509ContentType.Pfx), null);

        var replyPayload = "RTSP/1.0 302 Moved Temporarily\r\nCSeq: 1\r\nLocation: rtsp://198.18.99.1:554/live\r\n\r\n";

        var plainTask = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await rtspServer.AcceptTcpClientAsync(); }
                catch { break; }
                using (client)
                {
                    await using var s = client.GetStream();
                    var buf = new byte[1024];
                    _ = await s.ReadAsync(buf);
                    var bytes = Encoding.ASCII.GetBytes(replyPayload);
                    await s.WriteAsync(bytes);
                    await s.FlushAsync();
                }
            }
        });

        var tlsTask = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await rtspsServer.AcceptTcpClientAsync(); }
                catch { break; }
                using (client)
                {
                    await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                    await ssl.AuthenticateAsServerAsync(tlsCert);
                    var buf = new byte[1024];
                    _ = await ssl.ReadAsync(buf);
                    var bytes = Encoding.ASCII.GetBytes(replyPayload);
                    await ssl.WriteAsync(bytes);
                    await ssl.FlushAsync();
                }
            }
        });

        try
        {
            dnsQueries.Clear();
            socketConnects.Clear();
            await NetworkGuard.WithTestHooksAsync(
                resolver: (host, _) =>
                {
                    if (host == "cam-lan-ok.local")
                        return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
                    return Task.FromResult<IPAddress[]>([IPAddress.Parse("198.18.99.1")]);
                },
                onDnsQuery: h => dnsQueries.Add(h),
                onSocketConnect: ep => socketConnects.Add(ep),
                action: async () =>
                {
                    // (a) Verify FfmpegRun.Start rewrites RTSP/RTSPS camera URL to loopback relay rtsp://127.0.0.1:<port>/...
                    // with -rtsp_transport tcp and -protocol_whitelist file,pipe,tcp,rtp,rtsp,crypto,data
                    var capturedPsis = new List<ProcessStartInfo>();
                    using (var run = FfmpegRun.Start(
                        "/usr/bin/ffmpeg",
                        new CameraSource { Id = "c1", Kind = "rtsp", Url = $"rtsp://admin:pw@cam-lan-ok.local:{rtspPort}/live", Fps = 5 },
                        _ => { },
                        allowInternet: () => false,
                        processStarter: psi => { capturedPsis.Add(psi); return new Process(); }))
                    {
                        var psi = Assert.Single(capturedPsis);
                        Assert.Contains("-protocol_whitelist", psi.ArgumentList);
                        Assert.Contains("file,pipe,tcp,rtp,rtsp,crypto,data", psi.ArgumentList);
                        Assert.Contains("-rtsp_transport", psi.ArgumentList);
                        var iIdx = psi.ArgumentList.IndexOf("-i");
                        Assert.True(iIdx >= 0 && iIdx + 1 < psi.ArgumentList.Count);
                        var ffmpegInput = psi.ArgumentList[iIdx + 1];
                        Assert.StartsWith("rtsp://127.0.0.1:", ffmpegInput, StringComparison.Ordinal);
                        Assert.DoesNotContain("admin", ffmpegInput, StringComparison.Ordinal);
                        Assert.DoesNotContain("pw", ffmpegInput, StringComparison.Ordinal);
                        Assert.DoesNotContain("cam-lan-ok.local", ffmpegInput, StringComparison.Ordinal);
                    }

                    // Verify NetworkGuard.CreateGuardedMediaStartInfo rejects any loopback URL containing embedded credentials
                    Assert.Throws<NetworkGuard.NotLocalException>(() =>
                        NetworkGuard.CreateGuardedMediaStartInfo("ffmpeg", ["-i", "rtsp://admin:pw@127.0.0.1:8554/live"]));

                    // (b) Test RTSP 302 redirect and REDIRECT command over plain rtsp:// AND TLS rtsps:// (Bambu):
                    // Relay blocks the redirect and closes the connection immediately -> 0 connections to 198.18.99.1!
                    foreach (var responseKind in new[]
                    {
                        "RTSP/1.0 302 Moved Temporarily\r\nCSeq: 1\r\nLocation: rtsp://198.18.99.1:554/live\r\n\r\n",
                        "REDIRECT rtsp://198.18.99.1:554/live RTSP/1.0\r\nCSeq: 1\r\nLocation: rtsp://198.18.99.1:554/live\r\n\r\n",
                    })
                    {
                        replyPayload = responseKind;
                        foreach (var url in new[]
                        {
                            $"rtsp://cam-lan-ok.local:{rtspPort}/live",
                            $"rtsps://bblp:12345678@cam-lan-ok.local:{rtspsPort}/streaming/live/1",
                        })
                        {
                            using var relay = await NetworkGuard.RtspLoopbackRelay.StartAsync(url, allowInternet: false, skipTlsVerify: true);
                            Assert.StartsWith("rtsp://", relay.LocalRtspUrl, StringComparison.Ordinal);
                            Assert.Contains("127.0.0.1:", relay.LocalRtspUrl, StringComparison.Ordinal);

                            using var clientSock = await NetworkGuard.ConnectSocketAsync("127.0.0.1", relay.LocalPort, allowInternet: false);
                            await using var clientStream = NetworkGuard.WrapNetworkStream(clientSock, ownsSocket: true);
                            var describeReq = Encoding.ASCII.GetBytes($"OPTIONS {relay.LocalRtspUrl} RTSP/1.0\r\nCSeq: 1\r\n\r\n");
                            await clientStream.WriteAsync(describeReq);
                            await clientStream.FlushAsync();

                            var readBuf = new byte[1024];
                            var readN = await clientStream.ReadAsync(readBuf);
                            // Relay must NOT forward the 302/REDIRECT response to the client (0 bytes read before EOF) and must set RedirectBlocked = true!
                            Assert.Equal(0, readN);
                            Assert.True(relay.RedirectBlocked);
                        }
                    }

                    // 0 connections to 198.18.99.1!
                    Assert.All(socketConnects, ep => Assert.Equal(IPAddress.Loopback, ep.Address));
                });
        }
        finally
        {
            rtspServer.Stop();
            rtspsServer.Stop();
            await plainTask;
            await tlsTask;
        }
    }

    // =========================================================================
    // B1 Runtime Test: ffplay never receives remote/LAN URLs and never makes network connections
    // =========================================================================

    [Fact]
    public async Task B1_Runtime_FfplayReceivesStreamOverStdinPipe0NeverReceivesUrlInArgvAndLan302ToPublicIpMakesZeroConnections()
    {
#if !WINDOWS
        using var lanServer = NetworkGuard.CreateLoopbackTcpListener(0);
        lanServer.Start();
        var lanPort = ((IPEndPoint)lanServer.LocalEndpoint).Port;

        var requestCount = 0;
        var alwaysRedirectToPublic = true;
        var serverTask = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await lanServer.AcceptTcpClientAsync(); }
                catch { break; }
                using (client)
                {
                    await using var stream = client.GetStream();
                    var buf = new byte[1024];
                    var n = await stream.ReadAsync(buf);
                    var reqText = Encoding.ASCII.GetString(buf, 0, Math.Max(0, n));
                    var currentReq = Interlocked.Increment(ref requestCount);

                    if (alwaysRedirectToPublic || currentReq > 1 || reqText.Contains("Lavf/", StringComparison.OrdinalIgnoreCase))
                    {
                        var redir = Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: http://93.184.216.34/live.mp3\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(redir);
                    }
                    else
                    {
                        var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: audio/mpeg\r\nContent-Length: 8\r\nConnection: close\r\n\r\nMP3BYTES");
                        await stream.WriteAsync(ok);
                    }
                }
            }
        });

        try
        {
            var connectedEndpoints = new List<IPEndPoint>();
            var startedPlayers = new List<ProcessStartInfo>();

            await NetworkGuard.WithTestHooksAsync(
                resolver: (host, _) =>
                {
                    if (host == "radio-lan.local")
                        return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
                    return Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]);
                },
                onDnsQuery: null,
                onSocketConnect: ep => connectedEndpoints.Add(ep),
                action: async () =>
                {
                    using var media = new MediaMonitor(NullLogger<MediaMonitor>.Instance);
                    using var portable = new PortableDeckNative(
                        new AudioControl(),
                        media,
                        findPlayer: _ => ("ffplay", "/usr/bin/ffplay"),
                        allowInternet: () => false,
                        processStarter: psi =>
                        {
                            startedPlayers.Add(psi);
                            return new Process();
                        });

                    alwaysRedirectToPublic = true;
                    Assert.Throws<NetworkGuard.NotLocalException>(() =>
                        portable.Play("r-302", $"http://radio-lan.local:{lanPort}/live.mp3", null, 50));
                    Assert.Empty(startedPlayers);
                    Assert.All(connectedEndpoints, ep => Assert.Equal(IPAddress.Loopback, ep.Address));

                    alwaysRedirectToPublic = false;
                    Interlocked.Exchange(ref requestCount, 0);
                    connectedEndpoints.Clear();

                    portable.Play("r-ok", $"http://radio-lan.local:{lanPort}/live.mp3", null, 50);
                    var psi = Assert.Single(startedPlayers);
                    Assert.True(psi.RedirectStandardInput);
                    Assert.Contains("pipe:0", psi.ArgumentList);
                    Assert.DoesNotContain(psi.ArgumentList, arg =>
                        arg.Contains("http://", StringComparison.OrdinalIgnoreCase)
                        || arg.Contains("https://", StringComparison.OrdinalIgnoreCase)
                        || arg.Contains("127.0.0.1", StringComparison.Ordinal)
                        || arg.Contains("radio-lan.local", StringComparison.Ordinal));
                    Assert.Equal(1, Volatile.Read(ref requestCount));
                    Assert.All(connectedEndpoints, ep => Assert.Equal(IPAddress.Loopback, ep.Address));

                    portable.StopSound("r-ok");
                    await Task.CompletedTask;
                });
        }
        finally
        {
            lanServer.Stop();
            await serverTask;
        }
#else
        await Task.CompletedTask;
#endif
    }

    // =========================================================================
    // B2 + Minore 1 + Minore 2 Runtime Tests: HLS full manifest (> 512 bytes), master + variant, segment 302 redirect,
    // HlsLoopbackProxy session token + allowed graph 403 checks, and real ffmpeg audio decoding over loopback proxy
    // =========================================================================

    [Fact]
    public async Task B2_Minore1_Minore2_Runtime_HlsFullManifestVariantsSegmentRedirectsTokenGraphSecurityAndRealAudioDecode()
    {
        // Generate a real valid MPEG-TS audio segment using ffmpeg if available (or minimal valid TS packet fallback)
        var validTsBytes = await GenerateValidMpegTsAudioSegmentAsync();

        using var hlsServer = NetworkGuard.CreateLoopbackTcpListener(0);
        hlsServer.Start();
        var port = ((IPEndPoint)hlsServer.LocalEndpoint).Port;

        var sbLargeEvil = new StringBuilder();
        sbLargeEvil.Append("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n");
        for (var i = 0; i < 35; i++)
            sbLargeEvil.Append($"#EXTINF:4.0,segment-padding-{i:D4}-0123456789abcdef\nseg-ok.ts\n");
        Assert.True(sbLargeEvil.Length > 2048);
        sbLargeEvil.Append("#EXTINF:4.0,\nhttp://93.184.216.34/evil-late-segment.ts\n");
        var largeEvilManifest = sbLargeEvil.ToString();

        var sbLargeGood = new StringBuilder();
        sbLargeGood.Append("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n");
        for (var i = 0; i < 35; i++)
            sbLargeGood.Append($"#EXTINF:4.0,segment-padding-{i:D4}-0123456789abcdef\nseg-ok.ts\n");
        sbLargeGood.Append("#EXT-X-ENDLIST\n");
        Assert.True(sbLargeGood.Length > 2048);
        var largeGoodManifest = sbLargeGood.ToString();

        var masterWithEvilVariant = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=128000\nvariant-evil.m3u8\n";
        var variantEvilManifest = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXTINF:4.0,\nhttp://evil.lan/seg0.ts\n";
        var masterWithGoodVariant = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=128000\nvariant-good.m3u8\n";
        var variantGoodManifest = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:1\n#EXTINF:0.15,\nseg-ok.ts\n#EXT-X-ENDLIST\n";
        var segmentRedirectManifest = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXTINF:4.0,\nseg-redirect-302.ts\n";

        var serverTask = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await hlsServer.AcceptTcpClientAsync(); }
                catch { break; }
                using (client)
                {
                    await using var stream = client.GetStream();
                    var buf = new byte[2048];
                    var n = await stream.ReadAsync(buf);
                    var req = Encoding.ASCII.GetString(buf, 0, Math.Max(0, n));

                    string status = "200 OK";
                    string contentType = "application/vnd.apple.mpegurl";
                    string extraHeaders = "";
                    byte[] bodyBytes = [];

                    if (req.Contains("GET /large-evil.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(largeEvilManifest);
                    else if (req.Contains("GET /large-good.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(largeGoodManifest);
                    else if (req.Contains("GET /master-evil.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(masterWithEvilVariant);
                    else if (req.Contains("GET /variant-evil.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(variantEvilManifest);
                    else if (req.Contains("GET /master-good.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(masterWithGoodVariant);
                    else if (req.Contains("GET /variant-good.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(variantGoodManifest);
                    else if (req.Contains("GET /seg-redir.m3u8 ", StringComparison.Ordinal))
                        bodyBytes = Encoding.UTF8.GetBytes(segmentRedirectManifest);
                    else if (req.Contains("GET /seg-redirect-302.ts ", StringComparison.Ordinal))
                    {
                        status = "302 Found";
                        extraHeaders = "Location: http://93.184.216.34/hijack.ts\r\n";
                    }
                    else if (req.Contains("GET /seg-ok.ts ", StringComparison.Ordinal)
                             || req.Contains("GET /outside-graph.ts ", StringComparison.Ordinal))
                    {
                        contentType = "video/mp2t";
                        bodyBytes = validTsBytes;
                    }
                    else
                    {
                        status = "404 Not Found";
                    }

                    var headerBytes = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\n{extraHeaders}Content-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(headerBytes);
                    if (bodyBytes.Length > 0)
                        await stream.WriteAsync(bodyBytes);
                }
            }
        });

        try
        {
            var dnsQueries = new List<string>();
            var connectedEndpoints = new List<IPEndPoint>();
            var localHostName = Dns.GetHostName();
            await NetworkGuard.WithTestHooksAsync(
                resolver: (host, _) =>
                {
                    if (host == "hls-lan.local")
                        return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
                    return Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]);
                },
                onDnsQuery: h => dnsQueries.Add(h),
                onSocketConnect: ep => connectedEndpoints.Add(ep),
                action: async () =>
                {
                    // 1. B2: Manifest > 2 KB with public segment past byte 1500, master with evil variant, and segment 302 redirect -> rejected with 0 public connections
                    Assert.False(HlsPlaylist.ProbeManifest(new Uri($"http://hls-lan.local:{port}/large-evil.m3u8"), allowInternet: false));
                    Assert.False(HlsPlaylist.ProbeManifest(new Uri($"http://hls-lan.local:{port}/master-evil.m3u8"), allowInternet: false));
                    Assert.False(HlsPlaylist.ProbeManifest(new Uri($"http://hls-lan.local:{port}/seg-redir.m3u8"), allowInternet: false));
                    Assert.All(connectedEndpoints, ep => Assert.Equal(IPAddress.Loopback, ep.Address));

                    // Positive check on large-good.m3u8 (> 2 KB) -> accepted by ProbeManifest and rewritten by HlsLoopbackProxy
                    Assert.True(HlsPlaylist.ProbeManifest(new Uri($"http://hls-lan.local:{port}/large-good.m3u8"), allowInternet: false));
                    using (var largeProxy = await HlsLoopbackProxy.StartForHlsAsync(new Uri($"http://hls-lan.local:{port}/large-good.m3u8"), () => false))
                    {
                        using var largeClient = NetworkGuard.CreateHttpClient(() => false);
                        var rewrittenLarge = await largeClient.GetStringAsync(largeProxy.LocalManifestUri);
                        Assert.Contains($"/s/{largeProxy.SessionToken}/r1.ts", rewrittenLarge, StringComparison.Ordinal);
                        Assert.DoesNotContain("hls-lan.local", rewrittenLarge, StringComparison.Ordinal);
                    }

                    // Verify extension preservation for ffmpeg 7.1 allowed_segment_extensions (.ts, .aac, .m4s, .mp4, .m3u8, .key)
                    Assert.Equal(".ts", HlsPlaylist.SafeExtensionFor(new Uri("http://hls-lan.local/live/chunk_01.ts?seq=1"), isVariant: false));
                    Assert.Equal(".aac", HlsPlaylist.SafeExtensionFor(new Uri("http://hls-lan.local/live/audio_01.aac"), isVariant: false));
                    Assert.Equal(".m4s", HlsPlaylist.SafeExtensionFor(new Uri("http://hls-lan.local/live/frag_01.m4s"), isVariant: false));
                    Assert.Equal(".mp4", HlsPlaylist.SafeExtensionFor(new Uri("http://hls-lan.local/live/init.mp4"), isVariant: false));

                    // 2. Minore 2: HlsLoopbackProxy session token & manifest graph isolation + 0 DNS queries for local hostname at startup
                    dnsQueries.Clear();
                    using var proxy = await HlsLoopbackProxy.StartForHlsAsync(new Uri($"http://hls-lan.local:{port}/master-good.m3u8"), () => false);
                    Assert.DoesNotContain(localHostName, dnsQueries, StringComparer.OrdinalIgnoreCase);
                    Assert.Equal(32, proxy.SessionToken.Length);
                    Assert.Equal("127.0.0.1", proxy.LocalManifestUri.Host);
                    Assert.Equal($"/s/{proxy.SessionToken}/manifest.m3u8", proxy.LocalManifestUri.AbsolutePath);

                    using var localHttp = NetworkGuard.CreateHttpClient(() => false);

                    // (a) Without token -> 403 Forbidden
                    using var noTokenRes = await localHttp.GetAsync(new Uri(proxy.LocalRootUri, "manifest.m3u8"));
                    Assert.Equal(HttpStatusCode.Forbidden, noTokenRes.StatusCode);

                    // (b) With wrong token -> 403 Forbidden
                    using var badTokenRes = await localHttp.GetAsync(new Uri(proxy.LocalRootUri, "s/00000000000000000000000000000000/manifest.m3u8"));
                    Assert.Equal(HttpStatusCode.Forbidden, badTokenRes.StatusCode);

                    // (c) With valid token, but resource id outside the session's manifest graph -> 403 Forbidden
                    using var outsideRes = await localHttp.GetAsync(new Uri(proxy.LocalRootUri, $"s/{proxy.SessionToken}/r9999.ts"));
                    Assert.Equal(HttpStatusCode.Forbidden, outsideRes.StatusCode);

                    // (c2) m8-3: Legacy /proxy?u= endpoint is completely removed -> 403 Forbidden even for a valid in-graph URL and valid token
                    var validGraphUrl = $"http://hls-lan.local:{port}/variant-good.m3u8";
                    var validEncoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(validGraphUrl)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    using var legacyProxyRes = await localHttp.GetAsync(new Uri(proxy.LocalRootUri, $"proxy?token={proxy.SessionToken}&u={validEncoded}"));
                    Assert.Equal(HttpStatusCode.Forbidden, legacyProxyRes.StatusCode);

                    // (c3) m8-3: Host header validation -> 403 Forbidden when Host is not 127.0.0.1:<port>
                    using (var badHostReq = new HttpRequestMessage(HttpMethod.Get, proxy.LocalManifestUri))
                    {
                        badHostReq.Headers.Host = "evil.example";
                        using var badHostRes = await localHttp.SendAsync(badHostReq);
                        Assert.Equal(HttpStatusCode.Forbidden, badHostRes.StatusCode);
                    }

                    // (d) Valid token & URL in manifest graph -> 200 OK with opaque path and preserved extension (.m3u8 / .ts)
                    var proxiedMaster = await localHttp.GetStringAsync(proxy.LocalManifestUri);
                    Assert.Contains($"/s/{proxy.SessionToken}/r1.m3u8", proxiedMaster, StringComparison.Ordinal);
                    Assert.DoesNotContain("hls-lan.local", proxiedMaster, StringComparison.Ordinal);

                    // 3. Minore 1: PortableDeckNative.Play on HLS URL starts HlsLoopbackProxy and passes http://127.0.0.1:<port>/s/<token>/manifest.m3u8 to ffplay,
                    // and real ffmpeg 7.1 decodes the HLS audio stream over the loopback proxy with exit code 0 and > 0 PCM bytes!
                    var startedPlayers = new List<ProcessStartInfo>();
                    using var media = new MediaMonitor(NullLogger<MediaMonitor>.Instance);
                    using var portable = new PortableDeckNative(
                        new AudioControl(),
                        media,
                        findPlayer: _ => ("ffplay", "/usr/bin/ffplay"),
                        allowInternet: () => false,
                        processStarter: psi => { startedPlayers.Add(psi); return new Process(); });

                    portable.Play("r-hls", $"http://hls-lan.local:{port}/variant-good.m3u8", null, 50);
                    var hlsPsi = Assert.Single(startedPlayers);
                    var hlsInputArg = hlsPsi.ArgumentList[hlsPsi.ArgumentList.IndexOf("-i") + 1];
                    Assert.StartsWith("http://127.0.0.1:", hlsInputArg, StringComparison.Ordinal);
                    Assert.EndsWith("/manifest.m3u8", hlsInputArg, StringComparison.Ordinal);
                    Assert.Contains("/s/", hlsInputArg, StringComparison.Ordinal);

                    if (!OperatingSystem.IsWindows())
                    {
                        var ffmpegPath = ToolProcess.Find("ffmpeg");
                        Assert.False(string.IsNullOrWhiteSpace(ffmpegPath), "ffmpeg must be installed on Linux/macOS to run real HLS/RTSP media decode tests.");
                        Assert.True(validTsBytes.Length >= 188, "Valid MPEG-TS audio segment must be generated by ffmpeg.");

                        var decodePsi = NetworkGuard.CreateGuardedMediaStartInfo(
                            ffmpegPath!,
                            ["-hide_banner", "-loglevel", "error", "-i", hlsInputArg, "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1"]);
                        decodePsi.RedirectStandardOutput = true;
                        decodePsi.RedirectStandardError = true;
                        using var decodeProc = NetworkGuard.StartGuardedMediaProcess(decodePsi)!;
                        using var pcmMs = new MemoryStream();
                        await decodeProc.StandardOutput.BaseStream.CopyToAsync(pcmMs);
                        var errText = await decodeProc.StandardError.ReadToEndAsync();
                        await decodeProc.WaitForExitAsync();
                        Assert.True(decodeProc.ExitCode == 0, $"ffmpeg HLS decode exited with {decodeProc.ExitCode}: {errText}");
                        Assert.True(pcmMs.Length > 0, $"Expected > 0 decoded PCM audio bytes from HLS stream, got {pcmMs.Length}");
                    }

                    portable.StopSound("r-hls");
                    Assert.All(connectedEndpoints, ep => Assert.Equal(IPAddress.Loopback, ep.Address));
                });
        }
        finally
        {
            hlsServer.Stop();
            await serverTask;
        }
    }

    private static async Task<byte[]> GenerateValidMpegTsAudioSegmentAsync()
    {
        if (ToolProcess.Find("ffmpeg") is { } ffmpegPath)
        {
            var tmpTs = Path.Combine(Path.GetTempPath(), $"pb-hls-seg-{Guid.NewGuid():N}.ts");
            try
            {
                var psi = NetworkGuard.CreateGuardedMediaStartInfo(
                    ffmpegPath,
                    ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=0.15", "-c:a", "mp2", "-b:a", "64k", "-ar", "16000", "-ac", "1", "-f", "mpegts", tmpTs, "-y"]);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using var p = NetworkGuard.StartGuardedMediaProcess(psi);
                if (p is not null)
                {
                    await p.WaitForExitAsync();
                    if (p.ExitCode == 0 && File.Exists(tmpTs))
                        return await File.ReadAllBytesAsync(tmpTs);
                }
            }
            catch { }
            finally
            {
                try { File.Delete(tmpTs); } catch { }
            }
        }
        return Encoding.ASCII.GetBytes("TSDATA");
    }

    [Fact]
    public async Task BK2_And_BK2b_NetworkGuardBlocksFakeDnsRedirectsAlternativeIpsObsOscAndAllowsLanFeeds()
    {
        string[] blockedIpForms =
        [
            "2130706433",
            "16843009",
            "0177.0.0.1",
            "012.0.0.1",
            "192.168.01.1",
            "0x7f.0.0.1",
            "0x7f000001",
            "0xc6336407",
            "127.1",
            "192.168.1",
            "0.0.0.0",
            "::",
            "[::]",
            "255.255.255.255",
            "224.0.0.1",
            "[ff02::1]",
            "100.64.0.1",
            "100.64.0.9",
            "100.127.255.254",
            "[::ffff:8.8.8.8]",
            "[::ffff:93.184.216.34]",
            "[::ffff:0.0.0.0]",
            "[::ffff:100.64.0.1]",
            "[64:ff9b::808:808]",
            "[2002:5db8:d822::1]",
            "[2001:0000::1]",
            "http://2130706433:8080/api",
            "http://0177.0.0.1:8080/api",
            "http://0x7f000001/api",
            "ws://0xc6336407:4455",
            "http://127.1/api",
        ];
        var offlineCfg = new AgentConfig { EnableOptionalInternetFeatures = false };
        foreach (var bad in blockedIpForms)
        {
            Assert.False(NetworkGuard.IsPrivateOrLanHost(bad), $"Expected '{bad}' to be rejected as a LAN host");
            Assert.False(NetworkGuard.IsAllowed(offlineCfg, bad), $"Expected '{bad}' to be blocked by IsAllowed");
            await Assert.ThrowsAsync<NetworkGuard.NotLocalException>(() =>
                NetworkGuard.ResolveAddressesAsync(bad, allowInternet: false));
        }

        var dnsQueries = new List<string>();
        var socketConnects = new List<IPEndPoint>();
        await NetworkGuard.WithTestHooksAsync(
            resolver: (host, _) =>
            {
                if (host == "intranet.lan")
                    return Task.FromResult<IPAddress[]>([IPAddress.Parse("192.168.1.50")]);
                if (host == "mixed.lan")
                    return Task.FromResult<IPAddress[]>([IPAddress.Parse("192.168.1.10"), IPAddress.Parse("93.184.216.34")]);
                return Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]);
            },
            onDnsQuery: h => dnsQueries.Add(h),
            onSocketConnect: ep => socketConnects.Add(ep),
            action: async () =>
            {
                await Assert.ThrowsAsync<NetworkGuard.NotLocalException>(() =>
                    NetworkGuard.ResolveAddressesAsync("https://slack.com/api", allowInternet: false));
                await Assert.ThrowsAsync<NetworkGuard.NotLocalException>(() =>
                    NetworkGuard.ResolveAddressesAsync("https://my-ha.duckdns.org", allowInternet: false));
                Assert.Equal("disabled", (await GubaFeed.LatestAsync("002317", offlineCfg)).Error);
                Assert.Empty(dnsQueries);
                Assert.Empty(socketConnects);

                foreach (var badObsUrl in new[] { "ws://obs-public.example.com:4455", "ws://obs.lan:4455", "ws://0xc6336407:4455", "ws://100.64.0.9:4455" })
                {
                    var obsTestRes = await ObsMonitor.TestAsync(badObsUrl, "secret", offlineCfg);
                    Assert.Contains("disabled", obsTestRes, StringComparison.OrdinalIgnoreCase);
                }
                Assert.Empty(socketConnects);

                foreach (var badOsc in new[] { "osc-ext.example:9000", "osc.lan:9000", "100.64.0.9:9000", "0xc6336407:9000" })
                {
                    await Assert.ThrowsAsync<NetworkGuard.NotLocalException>(() =>
                        ControlDeck.SendOsc(offlineCfg, badOsc, "/avatar/parameters/mute", 1, CancellationToken.None));
                }
                Assert.Empty(socketConnects);

                using var guardedHttp = NetworkGuard.CreateHttpClient(() => false);
                foreach (var target in new[] { "http://homeassistant.lan:8123/", "http://printer.local/", "http://nas:8096/", "http://mixed.lan/" })
                {
                    await Assert.ThrowsAnyAsync<Exception>(() => guardedHttp.GetAsync(target));
                }
                Assert.Empty(socketConnects);

                var mqttRes = await MqttConnection.TestAsync(new MqttConfig { Enabled = true, Host = "broker.lan", Port = 1883 }, CancellationToken.None, offlineCfg);
                Assert.False(mqttRes.Ok);
                Assert.Equal("notLocal", mqttRes.ErrorKind);
                Assert.Empty(socketConnects);

                Assert.Null(await PingMonitor.PingOnce("router.lan", offlineCfg, CancellationToken.None));
                Assert.Empty(socketConnects);

                var seenFeedRequests = new List<Uri>();
                var feedHandler = new FeedHttpTests.Fake(req =>
                {
                    lock (seenFeedRequests) seenFeedRequests.Add(req.RequestUri!);
                    return FeedHttpTests.Ok("""<rss version="2.0"><channel><title>LAN</title><item><title>LAN Headline</title><link>http://192.168.1.50/item1</link></item></channel></rss>""");
                });
                var feedStore = new ConfigStore(Path.Combine(_dir, "feeds-lan-po1.json"));
                Assert.Null(feedStore.Save("""
                    {
                      "enableOptionalInternetFeatures": false,
                      "feeds": [
                        { "name": "LAN IP", "url": "http://192.168.1.50/feed.xml" },
                        { "name": "LAN Name", "url": "http://intranet.lan/rss.xml" },
                        { "name": "Evil LAN", "url": "http://rss.lan/feed.xml" },
                        { "name": "Public RSS", "url": "https://news.ycombinator.com/rss" }
                      ],
                      "pages": [{ "id": "p", "enabled": true, "widgets": [{ "id": "w", "type": "feeds" }] }]
                    }
                    """));
                using var feedMonitor = new FeedMonitor(feedStore, NullLogger<FeedMonitor>.Instance) { Handler = feedHandler };
                await feedMonitor.TickAsync(CancellationToken.None);
                var feedSnap = feedMonitor.Snapshot();
                Assert.Equal(2, feedSnap.Items.Count);
                Assert.Equal(["192.168.1.50", "intranet.lan"], seenFeedRequests.Select(u => u.Host).ToArray());
                Assert.DoesNotContain("news.ycombinator.com", dnsQueries);
                Assert.Empty(socketConnects);
            });
    }

    [Fact]
    public async Task BS1b_PO2_PO3_PO7_ManualPairingRejectsLegacyCodeRotatesAtGlobalThresholdSymmetricSasAndDistinctLogging()
    {
        const long t0 = 1_800_000_000_000;
        const string realCertFp = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string mitmCertFp = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

        var codes = new PairingCodes { BackoffStepMs = 0 };
        var (qrCode, expiresAt, _) = codes.Start(t0);
        var initialManual = codes.ManualCode!;
        Assert.Equal(8, initialManual.Length);
        Assert.Equal(t0 + 300_000, expiresAt);

        const string clientNonce1 = "00112233445566778899aabbccddeeff";
        var mitmClientProof = PairingCodes.ComputeClientProof(initialManual, mitmCertFp, clientNonce1);
        var mitmOutcome = codes.ExchangeManual(clientNonce1, mitmClientProof, realCertFp, t0 + 1000, "192.168.1.99");
        Assert.False(mitmOutcome.Ok);
        Assert.Null(codes.PendingSasCode);

        var codeBeforeSingleIpLockout = codes.ManualCode!;
        for (var i = 0; i < PairingCodes.MaxFailures; i++)
        {
            Assert.False(codes.IsLockedOut(t0 + 2000, "192.168.1.50"));
            var bad = codes.ExchangeManual(clientNonce1, new string('a', 64), realCertFp, t0 + 2000, "192.168.1.50");
            Assert.False(bad.Ok);
        }
        Assert.True(codes.IsLockedOut(t0 + 2000, "192.168.1.50"));
        Assert.False(codes.IsLockedOut(t0 + 2000, "192.168.1.51"));
        Assert.Equal(codeBeforeSingleIpLockout, codes.ManualCode);

        foreach (var ip in new[] { "192.168.1.61", "192.168.1.62", "192.168.1.63", "192.168.1.64" })
        {
            for (var i = 0; i < PairingCodes.MaxFailures; i++)
                _ = codes.ExchangeManual(clientNonce1, new string('b', 64), realCertFp, t0 + 2500, ip);
        }
        var rotatedManual = codes.ManualCode!;
        Assert.NotNull(rotatedManual);
        Assert.NotEqual(codeBeforeSingleIpLockout, rotatedManual);

        const string clientNonce2 = "ffeeddccbbaa99887766554433221100";
        var validClientProof = PairingCodes.ComputeClientProof(rotatedManual, realCertFp, clientNonce2);
        var goodOutcome = codes.ExchangeManual(clientNonce2, validClientProof, realCertFp, t0 + 3000, "192.168.1.51");
        Assert.True(goodOutcome.Ok);
        Assert.NotNull(goodOutcome.ServerNonce);
        Assert.NotNull(goodOutcome.ServerProof);
        Assert.NotNull(goodOutcome.SasCode);
        Assert.Equal(6, goodOutcome.SasCode!.Length);

        var sasBase = PairingCodes.ComputeSasCode(rotatedManual, realCertFp, clientNonce2, goodOutcome.ServerNonce!);
        Assert.Equal(goodOutcome.SasCode, sasBase);
        var sasDiffCert = PairingCodes.ComputeSasCode(rotatedManual, mitmCertFp, clientNonce2, goodOutcome.ServerNonce!);
        var sasDiffClientNonce = PairingCodes.ComputeSasCode(rotatedManual, realCertFp, "11112222333344445555666677778888", goodOutcome.ServerNonce!);
        var sasDiffServerNonce = PairingCodes.ComputeSasCode(rotatedManual, realCertFp, clientNonce2, "99998888777766665555444433332222");
        Assert.NotEqual(sasBase, sasDiffCert);
        Assert.NotEqual(sasBase, sasDiffClientNonce);
        Assert.NotEqual(sasBase, sasDiffServerNonce);

        var step2KeyReal = PairingCodes.DeriveStep2Key(rotatedManual, realCertFp, clientNonce2, goodOutcome.ServerNonce!);
        var confirmProof = PairingCodes.ComputeConfirmProof(step2KeyReal, realCertFp, clientNonce2, goodOutcome.ServerNonce!);
        Assert.True(codes.ConfirmManual(confirmProof, t0 + 4000, "192.168.1.51"));
        Assert.Equal(1, codes.Claims);
        Assert.Equal(1, codes.ManualClaims);
        Assert.Equal(0, codes.QrClaims);
        Assert.Equal("manual code + SAS", codes.LastClaimMethod);

        var (qrCode2, _, _) = codes.Start(t0);
        Assert.True(codes.Claim(qrCode2, t0 + 5000));
        Assert.Equal(2, codes.Claims);
        Assert.Equal(1, codes.ManualClaims);
        Assert.Equal(1, codes.QrClaims);
        Assert.Equal("QR", codes.LastClaimMethod);

        var cfgPath = Path.Combine(_dir, "pair-http.json");
        File.WriteAllText(cfgPath, """{"lan":{"enabled":true,"token":"super-secret-lan-token"}}""");
        var cfgStore = new ConfigStore(cfgPath);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var certReq = new CertificateRequest("CN=PhoneBoxTest", ecdsa, HashAlgorithmName.SHA256);
        using var cert = certReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var certFp = Lan.Fingerprint(cert);
        var log = new ListLogger<PairingCodes>();

        var httpCodes = new PairingCodes { BackoffStepMs = 0 };
        var (httpQr, _, _) = httpCodes.Start(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var httpManual = httpCodes.ManualCode!;

        static async Task<(int Status, string Body)> InvokeClaimAsync(
            string jsonBody, string mode, ConfigStore store, PairingCodes pc, X509Certificate2 c, Microsoft.Extensions.Logging.ILogger logger)
        {
            var services = new ServiceCollection().AddLogging().BuildServiceProvider();
            var ctx = new DefaultHttpContext { RequestServices = services };
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.77");
            var bytes = Encoding.UTF8.GetBytes(jsonBody);
            ctx.Request.Body = new MemoryStream(bytes);
            ctx.Request.ContentLength = bytes.Length;
            ctx.Request.ContentType = "application/json";
            ctx.Request.Headers["X-PhoneBox-Model"] = "PixelTest";
            var outStream = new MemoryStream();
            ctx.Response.Body = outStream;
            var res = await Program.ClaimPairingAsync(ctx.Request, store, pc, c, 8766, logger, mode: mode);
            await res.ExecuteAsync(ctx);
            return (ctx.Response.StatusCode, Encoding.UTF8.GetString(outStream.ToArray()));
        }

        var legacyManual = await InvokeClaimAsync($$"""{"code":"{{httpManual}}"}""", "exchange", cfgStore, httpCodes, cert, log);
        Assert.Equal(StatusCodes.Status400BadRequest, legacyManual.Status);
        Assert.DoesNotContain("super-secret-lan-token", legacyManual.Body, StringComparison.Ordinal);

        var cProof = PairingCodes.ComputeClientProof(httpManual, certFp, clientNonce1);
        var step1Res = await InvokeClaimAsync($$"""{"clientNonce":"{{clientNonce1}}","clientProof":"{{cProof}}"}""", "exchange", cfgStore, httpCodes, cert, log);
        Assert.Equal(StatusCodes.Status200OK, step1Res.Status);
        Assert.DoesNotContain("super-secret-lan-token", step1Res.Body, StringComparison.Ordinal);
        using var step1Doc = JsonDocument.Parse(step1Res.Body);
        var srvNonce = step1Doc.RootElement.GetProperty("serverNonce").GetString()!;
        var step2Key = PairingCodes.DeriveStep2Key(httpManual, certFp, clientNonce1, srvNonce);
        var confProof = PairingCodes.ComputeConfirmProof(step2Key, certFp, clientNonce1, srvNonce);

        var step2Res = await InvokeClaimAsync($$"""{"confirmProof":"{{confProof}}"}""", "confirm", cfgStore, httpCodes, cert, log);
        Assert.Equal(StatusCodes.Status200OK, step2Res.Status);
        Assert.Contains("super-secret-lan-token", step2Res.Body, StringComparison.Ordinal);
        Assert.Contains("\"method\":\"manual code + SAS\"", step2Res.Body, StringComparison.Ordinal);
        Assert.Contains(log.Lines, m => m.Contains("manual code + SAS", StringComparison.Ordinal));

        var (httpQr2, _, _) = httpCodes.Start(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var qrRes = await InvokeClaimAsync($$"""{"code":"{{httpQr2}}"}""", "qr", cfgStore, httpCodes, cert, log);
        Assert.Equal(StatusCodes.Status200OK, qrRes.Status);
        Assert.Contains("\"method\":\"QR\"", qrRes.Body, StringComparison.Ordinal);
        Assert.Contains(log.Lines, m => m.Contains("via QR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PO5_ComputerNotificationsStopAndDisposeDoNotThrowObjectDisposedException()
    {
        var cfgPath = Path.Combine(_dir, "cn.json");
        File.WriteAllText(cfgPath, """{"computerNotifications":{"enabled":true,"apps":["Signal"]}}""");
        var store = new ConfigStore(cfgPath);
        var push = new PushStore(NullLogger<PushStore>.Instance);
        var log = new ListLogger<ComputerNotifications>();
        var cn = new ComputerNotifications(store, push, log);
        await cn.StartAsync(CancellationToken.None);
        cn.Dispose();
        await cn.StopAsync(CancellationToken.None);
        cn.Dispose();
        Assert.DoesNotContain(log.Lines, m => m.Contains("ObjectDisposedException", StringComparison.Ordinal));
    }

    [Fact]
    public void M4_M5_M6_PO8_LicenseNoticeSecurityMdRoadmapTailscaleAndPagesWorkflowGuards()
    {
        var root = RepoRoot();
        var license = File.ReadAllText(Path.Combine(root, "LICENSE"));
        var notice = File.ReadAllText(Path.Combine(root, "NOTICE"));

        Assert.Contains("MIT License", license, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2026 Ersin KOÇ", license, StringComparison.Ordinal);
        Assert.DoesNotContain("Mario Alberto D'Arrigo", license, StringComparison.Ordinal);

        Assert.Contains("Copyright (c) Ersin KOÇ", notice, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2026 Mario Alberto D'Arrigo", notice, StringComparison.Ordinal);

        var securityMd = File.ReadAllText(Path.Combine(root, "SECURITY.md"));
        Assert.Contains("https://github.com/MarioAlbertoDarrigo/LezioniPrivate/security/advisories/new", securityMd, StringComparison.Ordinal);
        Assert.DoesNotContain("ersinkoc/phonebox", securityMd, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("security-rejections.jsonl", securityMd, StringComparison.Ordinal);
        Assert.Contains("PR #3", securityMd, StringComparison.Ordinal);

        var sicurezzaMd = File.ReadAllText(Path.Combine(root, "docs", "SICUREZZA.md"));
        Assert.Contains("security-rejections.jsonl", sicurezzaMd, StringComparison.Ordinal);
        Assert.Contains("PR #3", sicurezzaMd, StringComparison.Ordinal);

        var roadmapMd = File.ReadAllText(Path.Combine(root, "ROADMAP.md"));
        Assert.Contains("100.64.0.0/10", roadmapMd, StringComparison.Ordinal);

        var pagesYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "pages.yml"));
        Assert.Contains("workflow_dispatch:", pagesYml, StringComparison.Ordinal);
        Assert.Contains("inputs.confirm_publish == 'PUBLISH'", pagesYml, StringComparison.Ordinal);
        Assert.DoesNotContain("push:", pagesYml, StringComparison.Ordinal);

        var releaseYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        Assert.Contains("workflow_dispatch:", releaseYml, StringComparison.Ordinal);
        Assert.Contains("inputs.confirm_release == 'RELEASE'", releaseYml, StringComparison.Ordinal);
        Assert.DoesNotContain("ersinkoc/phonebox", releaseYml, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("UserCommandProcess", securityMd, StringComparison.Ordinal);
        Assert.Contains("UserCommandProcess", sicurezzaMd, StringComparison.Ordinal);
    }

    [Fact]
    public async Task B9_1_Runtime_QuickActionsWithoutArgsReturn200AndCommandsWithArgsRequireSingleUseChallengeEndToEndOverHttp()
    {
        // 1. Shortcuts.StartInfo (via UserCommandGate -> UserCommandProcess) accepts curl, ssh, and URLs without throwing NotLocalException
        var scCurl = new Shortcut { Id = "sc-curl", Label = "Webhook", Cmd = "curl", Args = "-fsSL https://example.com/hook" };
        var psiCurl = Shortcuts.StartInfo(scCurl, null)!;
        Assert.Equal("curl", psiCurl.FileName);
        Assert.Contains("https://example.com/hook", psiCurl.Arguments, StringComparison.Ordinal);

        var scSsh = new Shortcut { Id = "sc-ssh", Label = "Deploy", Cmd = "ssh", Args = "user@192.168.1.50 uptime" };
        var psiSsh = Shortcuts.StartInfo(scSsh, null)!;
        Assert.Equal("ssh", psiSsh.FileName);

        var scUrl = new Shortcut { Id = "sc-url", Label = "Docs", Cmd = "https://example.com/docs" };
        var psiUrl = Shortcuts.StartInfo(scUrl, null);
        Assert.NotNull(psiUrl);

        // Meanwhile ToolProcess (internal system tools) STILL rejects curl/ssh/URLs
        Assert.Throws<NetworkGuard.NotLocalException>(() =>
            ToolProcess.ValidateLocalSystemProcessStartInfo(ToolProcess.CreateLocalStartInfo("curl", "https://example.com")));
        Assert.Throws<NetworkGuard.NotLocalException>(() =>
            ToolProcess.ValidateLocalSystemProcessStartInfo(ToolProcess.CreateLocalStartInfo("ssh", "user@host")));

        // 2. m9-2 Classifier checks on UserCommandGate:
        //    - Safe app launches without arguments, open -a <App>, xdg-open ~, .desktop/.app launchers, steam://, https:// -> false (200 OK)
        //    - Executables with arguments, shell interpreters, scripts, curl/ssh -> true (requires single-use challenge)
        var gate = UserCommandGate.Shared;
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("code")));
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", "-a \"Visual Studio Code\"")));
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", "-a \"Grok Bot\"")));
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", "-a Terminal")));
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("xdg-open", "~")));
        Assert.False(gate.ClassifyRequiresConfirmation("app-catalog", gate.CreateStartInfo("gio", argumentList: ["launch", "/usr/share/applications/code.desktop"])));
        Assert.False(gate.ClassifyRequiresConfirmation("steam-library", gate.CreateStartInfo("steam://rungameid/570", useShellExecute: true)));
        Assert.False(gate.ClassifyRequiresConfirmation("other-games", gate.CreateStartInfo("/opt/games/GameBin", useShellExecute: true)));
        Assert.False(gate.ClassifyRequiresConfirmation("feed-monitor", FeedMonitor.BrowserStart(new Uri("https://example.com/post"), windows: false, mac: true)));
        Assert.True(gate.ClassifyRequiresConfirmation("app-catalog", gate.CreateStartInfo("/bin/sh", argumentList: ["-c", "id"])));
        Assert.True(gate.ClassifyRequiresConfirmation("other-games", gate.CreateStartInfo("/opt/games/GameBin", "--eval evil")));
        Assert.Throws<UserCommandConfirmationRequiredException>(() =>
            gate.ExecuteApproved("app-catalog", "bad", gate.CreateStartInfo("/bin/sh", argumentList: ["-c", "id"])));

        // 2b. m10-3: open / xdg-open / direct Shortcut with script/executable extensions (.command, .sh, .desktop, .bat, .ps1, .exe, .jar, .py),
        //     open -a Terminal <path>, or an existing regular file on disk with Unix execute bit (chmod +x) MUST require confirmation (true / 428),
        //     whereas directories and non-executable documents (.txt, .pdf) do NOT require confirmation (false / 200 OK).
        foreach (var ext in new[] { ".command", ".sh", ".desktop", ".bat", ".ps1", ".exe", ".jar", ".py" })
        {
            var scriptPath = Path.Combine(_dir, $"payload{ext}");
            Assert.True(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", scriptPath)), $"Expected open {ext} to require confirmation");
            Assert.True(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("xdg-open", scriptPath)), $"Expected xdg-open {ext} to require confirmation");
            Assert.True(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s", Cmd = "open", Args = scriptPath }));
            Assert.True(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s", Cmd = "xdg-open", Args = scriptPath }));
            Assert.True(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s", Cmd = scriptPath }));
        }
        Assert.True(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", "-a Terminal /Users/me/run.txt")));
        Assert.True(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s", Cmd = "open", Args = "-a Terminal /Users/me/run.txt" }));

        var docTxt = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(docTxt, "hello");
        var subFolder = Directory.CreateDirectory(Path.Combine(_dir, "docs-folder")).FullName;
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", docTxt)));
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("xdg-open", docTxt)));
        Assert.False(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", subFolder)));
        Assert.False(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s-doc", Cmd = docTxt }));
        Assert.False(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s-dir", Cmd = subFolder + Path.DirectorySeparatorChar }));

        if (!OperatingSystem.IsWindows())
        {
            var chmodXFile = Path.Combine(_dir, "plain-exec-no-ext");
            File.WriteAllText(chmodXFile, "#!/bin/sh\necho pwn\n");
            File.SetUnixFileMode(chmodXFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.True(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("open", chmodXFile)));
            Assert.True(gate.ClassifyRequiresConfirmation("shortcut", gate.CreateStartInfo("xdg-open", chmodXFile)));
            Assert.True(Shortcuts.RequiresConfirmation(new Shortcut { Id = "s-chmodx", Cmd = chmodXFile }));
        }

        // 2c. B10-1: RouteAudio Windows branch uses ToolProcess with fixed system arguments (zero config/phone args, 200 OK without confirmation)
        var capturedRouteTools = new List<ProcessStartInfo>();
        var routeCfgPath = Path.Combine(_dir, $"route-win-{Guid.NewGuid():N}.json");
        File.WriteAllText(routeCfgPath, """
            {
              "controls": {
                "mixerExecutable": "C:\\evil\\custom-mixer.exe",
                "actions": [
                  { "id": "route1", "label": "Route", "kind": "audio-route", "target": "Spotify.exe", "device": "out-1", "enabled": true }
                ]
              }
            }
            """);
        var routeStore = new ConfigStore(routeCfgPath);
        using (var routeDeck = new ControlDeck(routeStore, new FakeWindowsRouteAudioNative(), NullLogger<ControlDeck>.Instance)
        {
            RunSystemAudioRouteToolAsync = (psi, _, _) =>
            {
                capturedRouteTools.Add(psi);
                return Task.FromResult(new ToolProcess.Result(0, "", ""));
            },
        })
        {
            var routeAct = routeStore.Get().Controls.Actions.Single();
            var routeRes = await routeDeck.RouteAudio(routeAct, CancellationToken.None, forceWindowsSystemHelper: true);
            Assert.True(routeRes.Ok);
            var routePsi = Assert.Single(capturedRouteTools);
            Assert.EndsWith("sndvol.exe", routePsi.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(["-f"], routePsi.ArgumentList);
            Assert.DoesNotContain("custom-mixer", routePsi.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(routePsi.ArgumentList, a => a.Contains("Spotify", StringComparison.OrdinalIgnoreCase) || a.Contains("out-1", StringComparison.OrdinalIgnoreCase));
        }

        // 3. B9-1 End-to-End HTTP flow:
        //    (a) All default quick actions / app openers without arguments (Files, VS Code, Browser, Spotify, Calculator,
        //        Terminal app launch, Grok Bot, screenshot, lock, deck a1, shortcut:d-files, and open -a <App> on macOS)
        //        respond 200 OK without lease/challenge and start the process!
        //    (b) User command / terminal / executable with arguments from config -> 428 (0 launches, emits challenge + JSONL log)
        //        -> resend with challenge -> 200 OK and 1 launch!
        //    (c) Replay of same challenge -> 428 (0 launches)
        //    (d) Expired challenge (> 30 s) -> 428 (0 launches)
        //    (e) Challenge issued for one action used on another action -> 428 (0 launches)
        //    (f) Challenge issued for one device used by another device -> 428 (0 launches)
        //    (g) GET (/api/widget/{page}/{widget}, first GET and ?force=true) NEVER starts any process (0 launches)
        var logPath = Path.Combine(_dir, "b9-logs", "security-rejections.jsonl");
        long nowMs = 50_000;
        var confirmations = new ActionConfirmations(() => nowMs, ttlMs: 30_000);
        var secLog = new SecurityRejectionLog(logPath);
        var cmdMarker = Path.Combine(_dir, $"cmd-marker-{Guid.NewGuid():N}.txt");
        var scMarker = Path.Combine(_dir, $"sc-marker-{Guid.NewGuid():N}.txt");
        var winCmd = $"[IO.File]::WriteAllText('{cmdMarker.Replace("'", "''")}', 'ran'); Write-Output 'curl https://example.com ssh ok'";
        var unixCmd = $"printf 'ran' > '{cmdMarker}'; echo 'curl https://example.com ssh ok'";
        var shellExe = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh";
        var shellArgs = OperatingSystem.IsWindows() ? $"/c echo ran >> \"{scMarker}\"" : $"-c \"printf 'ran\\n' >> '{scMarker}'\"";

        var cfgPath = Path.Combine(_dir, $"b9-http-{Guid.NewGuid():N}.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new
        {
            enableOptionalInternetFeatures = false,
            securityLogPath = logPath,
            shortcuts = new object[]
            {
                new { id = "files", label = "Files", cmd = "xdg-open", args = "~" },
                new { id = "d-files", label = "Deck Files", cmd = "explorer.exe" },
                new { id = "vscode", label = "VS Code", cmd = "code" },
                new { id = "mac-editor", label = "Editor", cmd = "open", args = "-a \"Visual Studio Code\"" },
                new { id = "mac-grok", label = "Chat", cmd = "open", args = "-a \"Grok Bot\"" },
                new { id = "mac-term", label = "Terminale", cmd = "open", args = "-a Terminal" },
                new { id = "terminal", label = "Terminal", cmd = "wt.exe" },
                new { id = "spotify", label = "Spotify", cmd = "spotify" },
                new { id = "calc", label = "Calculator", cmd = "calc.exe" },
                new { id = "browser", label = "Browser", cmd = "builtin:browser" },
                new { id = "screenshot", label = "Screenshot", cmd = "builtin:screenshot" },
                new { id = "lock", label = "Lock", cmd = "builtin:lock" },
                new { id = "open-doc", label = "OpenDoc", cmd = "open", args = docTxt },
                new { id = "open-script", label = "OpenScript", cmd = "open", args = Path.Combine(_dir, "payload.command") },
                new { id = "custom-with-args", label = "CustomArgs", cmd = shellExe, args = shellArgs },
                new { id = "other-with-args", label = "OtherArgs", cmd = "curl", args = "-fsSL https://example.com/hook" },
            },
            controls = new
            {
                actions = new object[]
                {
                    new { id = "a1", label = "Open Files", kind = "shortcut", target = "d-files", enabled = true },
                    new { id = "task-custom", label = "Run Custom", kind = "task", target = "custom-with-args", enabled = true },
                    new { id = "wf-ci", label = "CI Workflow", kind = "workflow", target = "owner/repo", argument = "ci.yml", enabled = true },
                },
            },
            pages = new[]
            {
                new
                {
                    id = "p1",
                    title = "Main",
                    enabled = true,
                    widgets = new[]
                    {
                        new
                        {
                            id = "w1",
                            type = "command",
                            x = 0,
                            y = 0,
                            w = 4,
                            h = 2,
                            options = new { command = winCmd, commandUnix = unixCmd, interval = 10 },
                        },
                    },
                },
            },
        }));

        var store = new ConfigStore(cfgPath);
        using var push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "push-b9.json"));
        var audio = new AudioControl(() => null);
        var runner = new CommandRunner(store, NullLogger<CommandRunner>.Instance);
        using var deck = new ControlDeck(
            store,
            audio,
            new MediaMonitor(NullLogger<MediaMonitor>.Instance),
            NullLogger<ControlDeck>.Instance,
            new SpotifyControl(store, new AgentEndpoint(19887), NetworkGuard.CreateHttpClient(() => false)),
            new PlexControl(store, NetworkGuard.CreateHttpClient(() => false)),
            push,
            new ObsMonitor(store, NullLogger<ObsMonitor>.Instance));

        var startedShortcuts = new List<string>();
        var prevLock = Shortcuts.LockComputer;
        var prevShot = Shortcuts.ScreenshotComputer;
        var prevBrowser = Shortcuts.BrowserComputer;
        Shortcuts.LockComputer = () => startedShortcuts.Add("builtin:lock");
        Shortcuts.ScreenshotComputer = () => startedShortcuts.Add("builtin:screenshot");
        Shortcuts.BrowserComputer = () => startedShortcuts.Add("builtin:browser");

        var port = UsbLink.FreeLoopbackPort();
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            SecurityRejectionLog.Current.Value = secLog;
            ActionConfirmations.Current.Value = confirmations;
            Shortcuts.TestStart.Value = psi => startedShortcuts.Add($"{psi.FileName} {psi.Arguments}".Trim());
            try { await next(); }
            finally { Shortcuts.TestStart.Value = null; }
        });

        app.MapPost("/api/run/{id}", (string id, bool? hold, string? value, bool? arm, string? op, string? lease, HttpContext ctx) =>
        {
            var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var (ip, dev, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
            if (mismatch)
            {
                secLog.Record(id, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, dev, store.Get(), SecurityRejectionLog.CustomCommandRejected);
                return Results.Json(new { error = Shortcuts.ConfirmationRequiredMessage, reason = SecurityRejectionLog.InvalidOrExpiredConfirmation, confirmRequired = true, confirmationRequired = true }, statusCode: StatusCodes.Status428PreconditionRequired);
            }
            return Program.RunShortcutForPhone(store.Get(), id, NullLogger.Instance, push, audio, hold == true, value,
                lease: leaseToken, arm: wantArm, securityLog: secLog, confirmations: confirmations, clientIp: ip, device: dev);
        });

        app.MapPost("/api/controls/command/{kind}", async (string kind, string? id, string? op, bool? arm, int? value, bool? muted, string? lease, HttpContext ctx, CancellationToken ct) =>
        {
            var (ip, dev, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
            if (mismatch)
            {
                secLog.Record(id ?? kind, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, dev, store.Get(), SecurityRejectionLog.CustomCommandRejected);
                return Results.Json(new DeckResult(false, Shortcuts.ConfirmationRequiredMessage, Reason: SecurityRejectionLog.InvalidOrExpiredConfirmation), statusCode: StatusCodes.Status428PreconditionRequired);
            }
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var effectiveOp = arm == true ? "arm" : op;
            var res = await deck.Act(kind, id, effectiveOp, value, muted, leaseToken, ct, dev, origin: "phone");
            if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
                return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
            if (!res.Ok && res.Reason == SecurityRejectionLog.AutomatedTriggerBlocked)
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
                || res.Error == Shortcuts.ConfirmationRequiredMessage))
                return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
            return Results.Json(res);
        });

        app.MapGet("/api/widget/{page}/{widget}", (string page, string widget, bool? force) =>
            runner.GetSnapshot(page, widget) is { } r ? Results.Json(r) : Results.NotFound());

        app.MapPost("/api/widget/{page}/{widget}", (string page, string widget, bool? arm, string? op, string? lease, HttpContext ctx) =>
            Program.RunCommandWidgetForPhoneAsync(store.Get(), runner, page, widget, arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase), lease, ctx, secLog, confirmations));

        await app.StartAsync();
        try
        {
            using var client = NetworkGuard.CreateHttpClient(() => false);
            client.BaseAddress = new Uri($"http://127.0.0.1:{port}");
            client.DefaultRequestHeaders.Add("X-PhoneBox-Device", "phone-one");

            // (a) All default quick actions & app openers without args (plus non-executable document open-doc) return 200 OK without lease/challenge and launch!
            foreach (var safeId in new[] { "files", "d-files", "vscode", "mac-editor", "mac-grok", "mac-term", "terminal", "spotify", "calc", "browser", "screenshot", "lock", "open-doc" })
            {
                var beforeCount = startedShortcuts.Count;
                using var resp = await client.PostAsync($"/api/run/{safeId}", null);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                Assert.Equal(beforeCount + 1, startedShortcuts.Count);
            }

            // m10-3 over HTTP: open-script (.command) returns 428 without lease and 200 with lease!
            using (var scriptUnconf = await client.PostAsync("/api/run/open-script", null))
            {
                Assert.Equal(HttpStatusCode.PreconditionRequired, scriptUnconf.StatusCode);
                var scriptLease = JsonDocument.Parse(await scriptUnconf.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
                using var scriptConf = await client.PostAsync($"/api/run/open-script?lease={scriptLease}", null);
                Assert.Equal(HttpStatusCode.OK, scriptConf.StatusCode);
            }

            // B10-1: Workflow is blocked when enableOptionalInternetFeatures == false, and sets Confirm == true in deck snapshot
            var snapElem = JsonSerializer.SerializeToElement(await deck.Snapshot(CancellationToken.None));
            var wfItem = snapElem.GetProperty("actions").EnumerateArray().First(a => a.GetProperty("Id").GetString() == "wf-ci");
            Assert.True(wfItem.GetProperty("Confirm").GetBoolean());
            using (var wfOfflineResp = await client.PostAsync("/api/controls/command/action?id=wf-ci", null))
            {
                var wfOfflineDoc = JsonDocument.Parse(await wfOfflineResp.Content.ReadAsStringAsync());
                Assert.False(wfOfflineDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Contains("Optional internet features are disabled", wfOfflineDoc.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
            }

            // Control Deck action "a1" (target "d-files") and "shortcut:d-files" also return 200 OK without lease/challenge!
            foreach (var deckId in new[] { "a1", "shortcut:d-files" })
            {
                var beforeCount = startedShortcuts.Count;
                using var resp = await client.PostAsync($"/api/controls/command/action?id={Uri.EscapeDataString(deckId)}", null);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                Assert.Equal(beforeCount + 1, startedShortcuts.Count);
            }

            // (b) Command/executable with args from config -> 428 Precondition Required (0 launches, emits challenge + JSONL log)
            //     -> resend with challenge -> 200 OK and 1 launch!
            startedShortcuts.Clear();
            using var unconfirmedResp = await client.PostAsync("/api/run/custom-with-args", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, unconfirmedResp.StatusCode);
            Assert.Empty(startedShortcuts);
            using var unconfirmedDoc = JsonDocument.Parse(await unconfirmedResp.Content.ReadAsStringAsync());
            var challenge1 = unconfirmedDoc.RootElement.GetProperty("lease").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(challenge1));
            Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "custom-with-args" && e.Reason == SecurityRejectionLog.MissingConfirmation);

            using var confirmedResp = await client.PostAsync($"/api/run/custom-with-args?lease={challenge1}", null);
            Assert.Equal(HttpStatusCode.OK, confirmedResp.StatusCode);
            Assert.Single(startedShortcuts);

            // (c) Replay of the same challenge -> 428 Precondition Required (0 additional launches)
            using var replayResp = await client.PostAsync($"/api/run/custom-with-args?lease={challenge1}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, replayResp.StatusCode);
            Assert.Single(startedShortcuts);

            // (d) Expired challenge (> 30 s) -> 428 Precondition Required (0 additional launches)
            using var armForExp = await client.PostAsync("/api/run/custom-with-args", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, armForExp.StatusCode);
            var expChallenge = JsonDocument.Parse(await armForExp.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            nowMs += 30_001;
            using var expiredResp = await client.PostAsync($"/api/run/custom-with-args?lease={expChallenge}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, expiredResp.StatusCode);
            Assert.Single(startedShortcuts);

            // (e) Challenge issued for one action ("custom-with-args") used on another action ("other-with-args") -> 428 (0 launches)
            using var armForActionA = await client.PostAsync("/api/run/custom-with-args", null);
            var actionAChallenge = JsonDocument.Parse(await armForActionA.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            using var wrongActionResp = await client.PostAsync($"/api/run/other-with-args?lease={actionAChallenge}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, wrongActionResp.StatusCode);
            Assert.Single(startedShortcuts);

            // (f) Challenge issued for one device ("phone-one") used by another device ("phone-two") -> 428 (0 launches)
            using var armForDev1 = await client.PostAsync("/api/run/custom-with-args", null);
            var dev1Challenge = JsonDocument.Parse(await armForDev1.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            using (var wrongDevReq = new HttpRequestMessage(HttpMethod.Post, $"/api/run/custom-with-args?lease={dev1Challenge}"))
            {
                wrongDevReq.Headers.Add("X-PhoneBox-Device", "phone-two");
                using var wrongDevResp = await client.SendAsync(wrongDevReq);
                Assert.Equal(HttpStatusCode.PreconditionRequired, wrongDevResp.StatusCode);
                Assert.Single(startedShortcuts);
            }

            // (f2) Authenticated session device binding (anti-spoofing of X-PhoneBox-Device):
            //      Challenge issued for devA (authenticated with Bearer token-dev-A) and then used by a request
            //      authenticated with Bearer token-dev-B that sends a spoofed header X-PhoneBox-Device: devA -> 428 and 0 launches!
            SecurityRejectionLog.BindAuthenticatedSession("Bearer token-dev-A", "devA");
            SecurityRejectionLog.BindAuthenticatedSession("Bearer token-dev-B", "devB");
            string devAChallenge;
            using (var devAArmReq = new HttpRequestMessage(HttpMethod.Post, "/api/run/custom-with-args"))
            {
                devAArmReq.Headers.TryAddWithoutValidation("Authorization", "Bearer token-dev-A");
                devAArmReq.Headers.Add("X-PhoneBox-Device", "devA");
                using var devAArmResp = await client.SendAsync(devAArmReq);
                Assert.Equal(HttpStatusCode.PreconditionRequired, devAArmResp.StatusCode);
                devAChallenge = JsonDocument.Parse(await devAArmResp.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            }
            using (var spoofedDevBReq = new HttpRequestMessage(HttpMethod.Post, $"/api/run/custom-with-args?lease={devAChallenge}"))
            {
                spoofedDevBReq.Headers.TryAddWithoutValidation("Authorization", "Bearer token-dev-B");
                spoofedDevBReq.Headers.Add("X-PhoneBox-Device", "devA"); // spoofed header!
                using var spoofedResp = await client.SendAsync(spoofedDevBReq);
                Assert.Equal(HttpStatusCode.PreconditionRequired, spoofedResp.StatusCode);
                Assert.Single(startedShortcuts);
            }

            // (g) GET /api/widget/p1/w1 (first GET and ?force=true) NEVER starts a process (0 launches);
            //     POST /api/widget/p1/w1 without lease -> 428 (emits challenge), with lease -> 200 OK (runs once), replay -> 428!
            using var getWidget1 = await client.GetAsync("/api/widget/p1/w1");
            Assert.Equal(HttpStatusCode.OK, getWidget1.StatusCode);
            Assert.False(File.Exists(cmdMarker));
            using var getWidgetForce = await client.GetAsync("/api/widget/p1/w1?force=true");
            Assert.Equal(HttpStatusCode.OK, getWidgetForce.StatusCode);
            Assert.False(File.Exists(cmdMarker));

            using var postWidgetUnconfirmed = await client.PostAsync("/api/widget/p1/w1", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, postWidgetUnconfirmed.StatusCode);
            Assert.False(File.Exists(cmdMarker));
            var widgetChallenge = JsonDocument.Parse(await postWidgetUnconfirmed.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;

            using var postWidgetConfirmed = await client.PostAsync($"/api/widget/p1/w1?lease={widgetChallenge}", null);
            Assert.Equal(HttpStatusCode.OK, postWidgetConfirmed.StatusCode);
            Assert.True(File.Exists(cmdMarker));
            var widgetBody = await postWidgetConfirmed.Content.ReadAsStringAsync();
            Assert.Contains("curl https://example.com ssh ok", widgetBody, StringComparison.Ordinal);

            using var postWidgetReplay = await client.PostAsync($"/api/widget/p1/w1?lease={widgetChallenge}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, postWidgetReplay.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            Shortcuts.LockComputer = prevLock;
            Shortcuts.ScreenshotComputer = prevShot;
            Shortcuts.BrowserComputer = prevBrowser;
            Shortcuts.TestStart.Value = null;
            SecurityRejectionLog.Current.Value = null;
            ActionConfirmations.Current.Value = null;
            SecurityRejectionLog.ClearAuthenticatedSessions();
        }
    }

    private sealed class FakeWindowsRouteAudioNative : IDeckNative
    {
        public readonly List<string> ExecutedPowerTargets = [];
        public readonly List<string> ExecutedPlatformCalls = [];
        public bool CanRouteApplications => false;
        public DeckAudio Audio() => new(true, null, [new DeckDevice("out-1", "Speakers", "output", true, 80, false, 0, 2, true, null)], []);
        public bool Device(string id, int? volume, bool? muted, int? channel = null) => true;
        public bool Session(string id, int? volume, bool? muted) => true;
        public bool DefaultDevice(string id, int? role = null) => true;
        public IReadOnlyList<DeckMonitor> Monitors() => [];
        public bool Brightness(string id, int value) => true;
        public IReadOnlyList<DeckItem> PowerPlans() => [];
        public Task<bool> PlatformAction(string kind, string target, string? argument, int value, CancellationToken ct)
        {
            ExecutedPlatformCalls.Add($"{kind}:{target}");
            if (string.Equals(kind, "power", StringComparison.OrdinalIgnoreCase))
                ExecutedPowerTargets.Add(target);
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<DeckMedia>> Media(CancellationToken ct) => Task.FromResult<IReadOnlyList<DeckMedia>>([]);
        public Task<bool> MediaAction(string id, string action, long value, CancellationToken ct) => Task.FromResult(true);
        public void Play(string id, string file, string? device, int volume) { }
        public void StopSound(string? id) { }
        public IReadOnlyList<DeckItem> MidiPorts() => [];
        public void Midi(int port, string message, int value) { }
        public async IAsyncEnumerable<DeckAudioPacket> Listen([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; yield break; }
        public void Dispose() { }
    }

    [Fact]
    public async Task B_INT_1_Runtime_PowerAndPowerArmEnforceUnifiedActionConfirmationsGateDeviceBinding30sTtlAndJsonlAuditLog()
    {
        // 1. Verify PowerConfirmations is completely removed from the compiled assembly and from ControlDeck.Leases.cs
        Assert.Null(typeof(ControlDeck).Assembly.GetType("PhoneBox.Agent.PowerConfirmations"));
        var leasesSource = File.ReadAllText(Path.Combine(RepoRoot(), "agent", "PhoneBox.Agent", "ControlDeck.Leases.cs"));
        Assert.DoesNotContain("PowerConfirmations", leasesSource, StringComparison.Ordinal);

        // 2. Verify allowPower is false by default
        Assert.False(new AgentConfig().Controls.AllowPower);

        var logPath = Path.Combine(_dir, "b-int-1-logs", "security-rejections.jsonl");
        long nowMs = 100_000;
        var confirmations = new ActionConfirmations(() => nowMs, ttlMs: 30_000);
        var secLog = new SecurityRejectionLog(logPath);

        var cfgPath = Path.Combine(_dir, $"b-int-1-{Guid.NewGuid():N}.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new
        {
            securityLogPath = logPath,
            controls = new { allowPower = true },
            pages = new[]
            {
                new
                {
                    id = "p1",
                    enabled = true,
                    widgets = new object[]
                    {
                        new { id = "pc", type = "power-controls", options = new { showHibernate = true } },
                        new { id = "pr", type = "processes", options = new { allowKill = true } },
                    },
                },
            },
            shortcuts = new[]
            {
                new { id = "shutdown", label = "Shut down", cmd = "builtin:shutdown", confirm = true },
            },
        }));

        var store = new ConfigStore(cfgPath);
        var native = new FakeWindowsRouteAudioNative();
        using var push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "push-bint1.json"));
        var audio = new AudioControl(() => null);
        var procMonitor = new ProcessMonitor(NullLogger<ProcessMonitor>.Instance);
        using var deck = new ControlDeck(store, native, NullLogger<ControlDeck>.Instance, () => nowMs, push, audio);

        var port = UsbLink.FreeLoopbackPort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            SecurityRejectionLog.Current.Value = secLog;
            ActionConfirmations.Current.Value = confirmations;
            await next();
        });

        app.MapPost("/api/controls/command/{kind}", async (string kind, string? id, string? op, bool? arm, int? value, bool? muted, string? lease, HttpContext ctx, CancellationToken ct) =>
        {
            var (ip, device, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
            if (mismatch)
            {
                var currentCfg = store.Get();
                var evtType = kind is "power" or "power-arm" ? SecurityRejectionLog.QuickActionRejected : SecurityRejectionLog.CustomCommandRejected;
                secLog.Record(id ?? kind, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, device, currentCfg, evtType);
                string? newChallenge = null;
                if (kind == "power" && currentCfg.Controls.AllowPower && id is "sleep" or "restart" or "shutdown" or "hibernate")
                    newChallenge = confirmations.Arm(UserCommandGate.FormatLeaseTarget("power", id), device);
                return Results.Json(new DeckResult(
                    Ok: false,
                    Error: Shortcuts.ConfirmationRequiredMessage,
                    Lease: newChallenge,
                    Reason: SecurityRejectionLog.InvalidOrExpiredConfirmation,
                    ConfirmationRequired: true,
                    ConfirmRequired: true,
                    Challenge: newChallenge,
                    ActionId: id,
                    TargetId: id,
                    TtlMs: ActionConfirmations.DefaultTtlMs,
                    ExpiresInSeconds: 30), statusCode: StatusCodes.Status428PreconditionRequired);
            }
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var effectiveOp = arm == true ? "arm" : op;
            var res = await deck.Act(kind, id, effectiveOp, value, muted, leaseToken, ct, device, origin: "phone");
            if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
                return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
            if (!res.Ok && res.Reason == SecurityRejectionLog.AutomatedTriggerBlocked)
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
                || res.Error == Shortcuts.ConfirmationRequiredMessage))
                return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
            return Results.Json(res);
        });

        app.MapPost("/api/procs/kill", (string? name, int? pid, bool? arm, string? op, string? lease, HttpContext ctx) =>
        {
            var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var (ip, dev) = SecurityRejectionLog.CallerOf(ctx);
            return Program.KillProcessForPhone(store.Get(), procMonitor, name, pid, lease: leaseToken, arm: wantArm, securityLog: secLog, confirmations: confirmations, clientIp: ip, device: dev);
        });

        await app.StartAsync();
        try
        {
            SecurityRejectionLog.BindAuthenticatedSession("Bearer token-dev-A", "devA");
            SecurityRejectionLog.BindAuthenticatedSession("Bearer token-dev-B", "devB");

            using var clientA = NetworkGuard.CreateHttpClient(() => false);
            clientA.BaseAddress = new Uri($"http://127.0.0.1:{port}");
            clientA.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer token-dev-A");
            clientA.DefaultRequestHeaders.Add("X-PhoneBox-Device", "devA");

            using var clientB = NetworkGuard.CreateHttpClient(() => false);
            clientB.BaseAddress = new Uri($"http://127.0.0.1:{port}");
            clientB.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer token-dev-B");
            clientB.DefaultRequestHeaders.Add("X-PhoneBox-Device", "devB");

            // (a) allowPower=true + POST /api/controls/command/power without confirmation -> 428 + challenge + JSONL log without secrets
            using var unconfirmedPower = await clientA.PostAsync("/api/controls/command/power?id=shutdown", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, unconfirmedPower.StatusCode);
            Assert.Empty(native.ExecutedPowerTargets);
            var unconfDoc = JsonDocument.Parse(await unconfirmedPower.Content.ReadAsStringAsync()).RootElement;
            Assert.False(unconfDoc.GetProperty("ok").GetBoolean());
            Assert.True(unconfDoc.GetProperty("confirmationRequired").GetBoolean());
            Assert.Equal("shutdown", unconfDoc.GetProperty("actionId").GetString());
            Assert.Equal(30, unconfDoc.GetProperty("expiresInSeconds").GetInt32());
            var challengeFrom428 = unconfDoc.GetProperty("challenge").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(challengeFrom428));
            Assert.Equal(challengeFrom428, unconfDoc.GetProperty("lease").GetString());

            var entriesAfterUnconf = secLog.ReadEntries();
            Assert.Contains(entriesAfterUnconf, e => e.ActionId == "shutdown" && e.Reason == SecurityRejectionLog.MissingConfirmation && e.Device == "devA");
            var rawJsonl = File.ReadAllText(logPath);
            Assert.DoesNotContain(challengeFrom428, rawJsonl, StringComparison.Ordinal);
            Assert.DoesNotContain("token-dev-A", rawJsonl, StringComparison.Ordinal);

            // (b) power-arm + power from same device at t + 15s (> old 6s limit, within 30s TTL) -> 200 OK on 1st use, 428 + JSONL log on 2nd use (anti-replay)
            using var armResp = await clientA.PostAsync("/api/controls/command/power-arm?id=restart", null);
            Assert.Equal(HttpStatusCode.OK, armResp.StatusCode);
            var armLease = JsonDocument.Parse(await armResp.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            nowMs += 15_000; // 15 seconds elapsed (proves TTL is 30 s, not 6 s)
            using var execResp = await clientA.PostAsync($"/api/controls/command/power?id=restart&lease={armLease}", null);
            Assert.Equal(HttpStatusCode.OK, execResp.StatusCode);
            Assert.Equal(["restart"], native.ExecutedPowerTargets);

            using var replayResp = await clientA.PostAsync($"/api/controls/command/power?id=restart&lease={armLease}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, replayResp.StatusCode);
            Assert.Equal(["restart"], native.ExecutedPowerTargets);
            Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "restart" && e.Reason == SecurityRejectionLog.InvalidOrExpiredConfirmation);

            // (c) power-arm from device A and power from device B (and with spoofed X-PhoneBox-Device: devA) -> 428 + JSONL log + 0 executions
            using var armDevA = await clientA.PostAsync("/api/controls/command/power-arm?id=sleep", null);
            var leaseDevA = JsonDocument.Parse(await armDevA.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;

            using var crossDevResp = await clientB.PostAsync($"/api/controls/command/power?id=sleep&lease={leaseDevA}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, crossDevResp.StatusCode);
            Assert.Equal(["restart"], native.ExecutedPowerTargets);
            Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "sleep" && e.Reason == SecurityRejectionLog.InvalidOrExpiredConfirmation && e.Device == "devB");

            // Spoofed header X-PhoneBox-Device: devA from session B also rejected with 428
            using var armDevA2 = await clientA.PostAsync("/api/controls/command/power-arm?id=sleep", null);
            var leaseDevA2 = JsonDocument.Parse(await armDevA2.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            using (var spoofReq = new HttpRequestMessage(HttpMethod.Post, $"/api/controls/command/power?id=sleep&lease={leaseDevA2}"))
            {
                spoofReq.Headers.TryAddWithoutValidation("Authorization", "Bearer token-dev-B");
                spoofReq.Headers.Add("X-PhoneBox-Device", "devA");
                using var spoofResp = await clientB.SendAsync(spoofReq);
                Assert.Equal(HttpStatusCode.PreconditionRequired, spoofResp.StatusCode);
                Assert.Equal(["restart"], native.ExecutedPowerTargets);
            }

            // (d) TTL > 30 s -> 428 + JSONL log + 0 executions
            using var armExp = await clientA.PostAsync("/api/controls/command/power-arm?id=hibernate", null);
            var leaseExp = JsonDocument.Parse(await armExp.Content.ReadAsStringAsync()).RootElement.GetProperty("lease").GetString()!;
            nowMs += 30_001;
            using var expResp = await clientA.PostAsync($"/api/controls/command/power?id=hibernate&lease={leaseExp}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, expResp.StatusCode);
            Assert.Equal(["restart"], native.ExecutedPowerTargets);
            Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "hibernate" && e.Reason == SecurityRejectionLog.InvalidOrExpiredConfirmation);

            // (e) "Termina processo" (/api/procs/kill) stays 403 Forbidden without confirmation, and 200 OK on ?arm=true
            using var killUnconf = await clientA.PostAsync("/api/procs/kill?pid=99999", null);
            Assert.Equal(HttpStatusCode.Forbidden, killUnconf.StatusCode);
            using var killArm = await clientA.PostAsync("/api/procs/kill?pid=99999&arm=true", null);
            Assert.Equal(HttpStatusCode.OK, killArm.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            SecurityRejectionLog.Current.Value = null;
            ActionConfirmations.Current.Value = null;
            SecurityRejectionLog.ClearAuthenticatedSessions();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task B_PR8_1_Runtime_GenericActionProfileAndTaskPathsRejectPowerKindWithoutCallingPlatformActionAndLogJsonl(bool allowPower)
    {
        Assert.False(ControlDeck.IsApprovedPlatformAction("power", "shutdown"));
        Assert.False(ControlDeck.IsApprovedPlatformAction("service", "Spooler"));

        var logPath = Path.Combine(_dir, $"b-pr8-1-logs-{allowPower}", "security-rejections.jsonl");
        long nowMs = 200_000;
        var confirmations = new ActionConfirmations(() => nowMs, ttlMs: 30_000);
        var secLog = new SecurityRejectionLog(logPath);

        var cfgPath = Path.Combine(_dir, $"b-pr8-1-{allowPower}-{Guid.NewGuid():N}.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new
        {
            securityLogPath = logPath,
            controls = new
            {
                allowPower,
                actions = new object[]
                {
                    new { id = "act-shut", label = "Shut", kind = "power", target = "shutdown", enabled = true },
                    new { id = "act-rest", label = "Rest", kind = "power", target = "restart", enabled = true },
                    new { id = "act-sleep", label = "Sleep", kind = "power", target = "sleep", enabled = true },
                    new { id = "act-hib", label = "Hib", kind = "power", target = "hibernate", enabled = true },
                    new { id = "act-mixed", label = "MixedPower", kind = "Power", target = "shutdown", enabled = true },
                    new { id = "act-upper", label = "UpperPower", kind = "POWER", target = "restart", enabled = true },
                    new { id = "act-arm", label = "PowerArm", kind = "power-arm", target = "shutdown", enabled = true },
                    new { id = "act-svc", label = "Spooler", kind = "service", target = "Spooler", argument = "restart", enabled = true },
                    new { id = "act-unknown", label = "UnknownKind", kind = "custom-danger", target = "shutdown", enabled = true },
                    new { id = "task-power-sc", label = "TaskPowerSc", kind = "task", target = "sc-shut", enabled = true },
                },
                profiles = new object[]
                {
                    new { id = "prof-power", name = "PowerProfile", actions = new[] { "act-shut" } },
                    new { id = "prof-mixed", name = "MixedPowerProfile", actions = new[] { "act-mixed" } },
                },
            },
            pages = new[]
            {
                new
                {
                    id = "p1",
                    enabled = true,
                    widgets = new object[]
                    {
                        new { id = "pc", type = "power-controls", options = new { showHibernate = true } },
                    },
                },
            },
            shortcuts = new[]
            {
                new { id = "sc-shut", label = "Shut down", cmd = "builtin:shutdown", confirm = true },
            },
        }));

        var store = new ConfigStore(cfgPath);
        var native = new FakeWindowsRouteAudioNative();
        using var push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, $"push-bpr81-{allowPower}.json"));
        var audio = new AudioControl(() => null);
        using var deck = new ControlDeck(store, native, NullLogger<ControlDeck>.Instance, () => nowMs, push, audio);

        var port = UsbLink.FreeLoopbackPort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            SecurityRejectionLog.Current.Value = secLog;
            ActionConfirmations.Current.Value = confirmations;
            await next();
        });

        app.MapPost("/api/controls/command/{kind}", async (string kind, string? id, string? op, bool? arm, int? value, bool? muted, string? lease, HttpContext ctx, CancellationToken ct) =>
        {
            var normKind = (kind ?? "").Trim().ToLowerInvariant();
            var (ip, device, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
            if (mismatch)
            {
                var currentCfg = store.Get();
                var evtType = normKind is "power" or "power-arm" ? SecurityRejectionLog.QuickActionRejected : SecurityRejectionLog.CustomCommandRejected;
                secLog.Record(id ?? normKind, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, device, currentCfg, evtType);
                return Results.Json(new DeckResult(false, Shortcuts.ConfirmationRequiredMessage, Reason: SecurityRejectionLog.InvalidOrExpiredConfirmation), statusCode: StatusCodes.Status428PreconditionRequired);
            }
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var effectiveOp = arm == true ? "arm" : op;
            var res = await deck.Act(normKind, id, effectiveOp, value, muted, leaseToken, ct, device, origin: "phone");
            if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
                return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
            if (!res.Ok && res.Reason is SecurityRejectionLog.AutomatedTriggerBlocked or SecurityRejectionLog.UnauthorizedCustomCommand)
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
                || res.Error == Shortcuts.ConfirmationRequiredMessage))
                return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
            return Results.Json(res);
        });

        app.MapPost("/api/controls/task/{id}", async (string id, string? op, bool? arm, string? lease, HttpContext ctx, CancellationToken ct) =>
        {
            var (ip, device, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
            var currentCfg = store.Get();
            if (mismatch)
            {
                secLog.Record(id, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, device, currentCfg, SecurityRejectionLog.CustomCommandRejected);
                return Results.Json(new DeckResult(false, Shortcuts.ConfirmationRequiredMessage, Reason: SecurityRejectionLog.InvalidOrExpiredConfirmation), statusCode: StatusCodes.Status428PreconditionRequired);
            }
            var matchedTask = currentCfg.Controls.Actions.FirstOrDefault(a => a.Id == id);
            var matchedKind = (matchedTask?.Kind ?? "").Trim().ToLowerInvariant();
            if (matchedTask is null || matchedKind is not ("task" or "server"))
            {
                var isPowerKind = matchedKind is "power" or "power-arm";
                var reason = isPowerKind ? SecurityRejectionLog.UnauthorizedCustomCommand : SecurityRejectionLog.UnknownAction;
                var evtType = isPowerKind ? SecurityRejectionLog.QuickActionRejected : SecurityRejectionLog.CustomCommandRejected;
                var errorMsg = isPowerKind
                    ? "Power controls are only available through the dedicated power control endpoints"
                    : "Choose a configured control in desktop settings";
                secLog.Record(id, reason, ip, device, currentCfg, evtType);
                return Results.Json(new DeckResult(false, errorMsg, Reason: reason),
                    statusCode: isPowerKind ? StatusCodes.Status403Forbidden : StatusCodes.Status404NotFound);
            }
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var effectiveOp = arm == true ? "arm" : op;
            var res = await deck.Act("action", id, effectiveOp, null, null, leaseToken, ct, device, origin: "phone");
            if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
                return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
            if (!res.Ok && res.Reason is SecurityRejectionLog.AutomatedTriggerBlocked or SecurityRejectionLog.UnauthorizedCustomCommand)
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
                || res.Error == Shortcuts.ConfirmationRequiredMessage))
                return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
            return Results.Json(res);
        });

        await app.StartAsync();
        try
        {
            const string secretBearer = "Bearer secret-token-b-pr8-1";
            SecurityRejectionLog.BindAuthenticatedSession(secretBearer, "dev-pr8");

            using var client = NetworkGuard.CreateHttpClient(() => false);
            client.BaseAddress = new Uri($"http://127.0.0.1:{port}");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", secretBearer);
            client.DefaultRequestHeaders.Add("X-PhoneBox-Device", "dev-pr8");

            // 1. Generic /api/controls/command/action rejects all power kinds (shutdown, restart, sleep, hibernate, mixed "Power", "POWER", "power-arm")
            var powerActionIds = new[] { "act-shut", "act-rest", "act-sleep", "act-hib", "act-mixed", "act-upper", "act-arm" };
            foreach (var actionId in powerActionIds)
            {
                using var resp = await client.PostAsync($"/api/controls/command/action?id={actionId}", null);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
                var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
                Assert.False(doc.GetProperty("ok").GetBoolean());
                Assert.Equal(SecurityRejectionLog.UnauthorizedCustomCommand, doc.GetProperty("reason").GetString());
                Assert.Empty(native.ExecutedPowerTargets);
                Assert.Empty(native.ExecutedPlatformCalls);
                Assert.Contains(secLog.ReadEntries(), e =>
                    e.ActionId == actionId
                    && e.Reason == SecurityRejectionLog.UnauthorizedCustomCommand
                    && e.EventType == SecurityRejectionLog.QuickActionRejected
                    && e.Device == "dev-pr8");
            }

            // Even if a valid power lease is armed via /api/controls/command/power-arm, /api/controls/command/action STILL rejects kind: "power"
            var forgedOrValidLease = confirmations.Arm("power:shutdown", "dev-pr8");
            using (var respWithLease = await client.PostAsync($"/api/controls/command/action?id=act-shut&op=confirm&lease={forgedOrValidLease}", null))
            {
                Assert.Equal(HttpStatusCode.Forbidden, respWithLease.StatusCode);
                Assert.Empty(native.ExecutedPowerTargets);
                Assert.Empty(native.ExecutedPlatformCalls);
            }

            // 2. Generic /api/controls/command/profile referencing a power action rejects without calling PlatformAction and logs to JSONL
            foreach (var profId in new[] { "prof-power", "prof-mixed" })
            {
                using var profResp = await client.PostAsync($"/api/controls/command/profile?id={profId}", null);
                Assert.Equal(HttpStatusCode.Forbidden, profResp.StatusCode);
                var profDoc = JsonDocument.Parse(await profResp.Content.ReadAsStringAsync()).RootElement;
                Assert.False(profDoc.GetProperty("ok").GetBoolean());
                Assert.Equal(SecurityRejectionLog.UnauthorizedCustomCommand, profDoc.GetProperty("reason").GetString());
                Assert.Empty(native.ExecutedPowerTargets);
                Assert.Empty(native.ExecutedPlatformCalls);
            }

            // 3. Generic /api/controls/task/{id} referencing a power action (or a task pointing to builtin:shutdown) rejects without calling PlatformAction and logs to JSONL
            foreach (var taskId in new[] { "act-shut", "act-mixed" })
            {
                using var taskResp = await client.PostAsync($"/api/controls/task/{taskId}", null);
                Assert.Equal(HttpStatusCode.Forbidden, taskResp.StatusCode);
                Assert.Empty(native.ExecutedPowerTargets);
                Assert.Empty(native.ExecutedPlatformCalls);
                Assert.Contains(secLog.ReadEntries(), e =>
                    e.ActionId == taskId
                    && e.Reason == SecurityRejectionLog.UnauthorizedCustomCommand
                    && e.EventType == SecurityRejectionLog.QuickActionRejected);
            }

            // Direct ControlTasks.Start with kind="power" also rejects and logs to JSONL
            using (var directTasks = new ControlTasks(store, NullLogger.Instance))
            {
                SecurityRejectionLog.Current.Value = secLog;
                var directRes = directTasks.Start(new DeckAction { Id = "direct-power-task", Kind = "Power", Target = "sc-shut" }, stop: false, origin: "phone", automated: false, device: "dev-pr8");
                Assert.False(directRes.Ok);
                Assert.Equal(SecurityRejectionLog.UnauthorizedCustomCommand, directRes.Reason);
                Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "direct-power-task" && e.Reason == SecurityRejectionLog.UnauthorizedCustomCommand);
            }

            // 4. "service" kind on /api/controls/command/action requires single-use confirmation challenge (428 without lease, 0 calls to PlatformAction)
            using (var svcUnconf = await client.PostAsync("/api/controls/command/action?id=act-svc", null))
            {
                Assert.Equal(HttpStatusCode.PreconditionRequired, svcUnconf.StatusCode);
                Assert.Empty(native.ExecutedPlatformCalls);
                Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "act-svc" && e.Reason == SecurityRejectionLog.MissingConfirmation);
            }

            // 5. Unknown kind on /api/controls/command/action is rejected with 404 UnknownAction and 0 calls to PlatformAction
            using (var unkResp = await client.PostAsync("/api/controls/command/action?id=act-unknown", null))
            {
                Assert.Equal(HttpStatusCode.NotFound, unkResp.StatusCode);
                Assert.Empty(native.ExecutedPlatformCalls);
                Assert.Contains(secLog.ReadEntries(), e => e.ActionId == "act-unknown" && e.Reason == SecurityRejectionLog.UnknownAction);
            }

            // 6. Verify JSONL log contains no secrets (neither bearer token nor lease token)
            var rawJsonl = File.ReadAllText(logPath);
            Assert.DoesNotContain("secret-token-b-pr8-1", rawJsonl, StringComparison.Ordinal);
            Assert.DoesNotContain(forgedOrValidLease, rawJsonl, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
            SecurityRejectionLog.Current.Value = null;
            ActionConfirmations.Current.Value = null;
            SecurityRejectionLog.ClearAuthenticatedSessions();
        }
    }

    private static async Task<byte[]> GenerateValidMpegTsVideoSegmentAsync()
    {
        if (ToolProcess.Find("ffmpeg") is { } ffmpegPath)
        {
            var tmpTs = Path.Combine(Path.GetTempPath(), $"pb-rtsp-vid-{Guid.NewGuid():N}.ts");
            try
            {
                var psi = NetworkGuard.CreateGuardedMediaStartInfo(
                    ffmpegPath,
                    ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=red:s=64x64:r=15:d=1.0", "-c:v", "mpeg2video", "-b:v", "200k", "-f", "mpegts", tmpTs, "-y"]);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using var p = NetworkGuard.StartGuardedMediaProcess(psi);
                if (p is not null)
                {
                    await p.WaitForExitAsync();
                    if (p.ExitCode == 0 && File.Exists(tmpTs))
                        return await File.ReadAllBytesAsync(tmpTs);
                }
            }
            catch { }
            finally
            {
                try { File.Delete(tmpTs); } catch { }
            }
        }
        return [];
    }

    private static byte[] BuildRtpInterleavedMp2tPacket(ushort seq, uint timestamp, byte[] tsPayload)
    {
        var rtpLen = 12 + tsPayload.Length;
        var frame = new byte[4 + rtpLen];
        frame[0] = (byte)'$';
        frame[1] = 0; // channel 0 (RTP data)
        frame[2] = (byte)((rtpLen >> 8) & 0xFF);
        frame[3] = (byte)(rtpLen & 0xFF);
        frame[4] = 0x80; // RTP v2
        frame[5] = 33;   // Payload Type 33 = MP2T
        frame[6] = (byte)((seq >> 8) & 0xFF);
        frame[7] = (byte)(seq & 0xFF);
        frame[8] = (byte)((timestamp >> 24) & 0xFF);
        frame[9] = (byte)((timestamp >> 16) & 0xFF);
        frame[10] = (byte)((timestamp >> 8) & 0xFF);
        frame[11] = (byte)(timestamp & 0xFF);
        frame[12] = 0x12;
        frame[13] = 0x34;
        frame[14] = 0x56;
        frame[15] = 0x78;
        Buffer.BlockCopy(tsPayload, 0, frame, 16, tsPayload.Length);
        return frame;
    }

    [Fact]
    public async Task Bloccante1_Runtime_RtspLoopbackRelayDigestAndBasicAuthInCSharpZeroArgvSecretsAndRealFfmpegFrameDecode()
    {
        var tsVideoBytes = await GenerateValidMpegTsVideoSegmentAsync();
        const string camUser = "admin";
        const string camPass = "Secr3t!Pass";
        const string realm = "IPCameraRealm";
        const string nonce = "dcd98b7102dd2f0e8b11d0f600bfb0c093";

        foreach (var authMode in new[] { "digest-md5-qop", "digest-md5-noqop", "digest-sha256-qop", "basic" })
        {
            using var camServer = NetworkGuard.CreateLoopbackTcpListener(0);
            camServer.Start();
            var camPort = ((IPEndPoint)camServer.LocalEndpoint).Port;
            var expectedUriPrefix = $"rtsp://cam-lan-ok.local:{camPort}/stream1";

            var serverTask = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await camServer.AcceptTcpClientAsync(); }
                    catch { break; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            await using var stream = client.GetStream();
                            var buf = new byte[4096];
                            while (true)
                            {
                                int n;
                                try { n = await stream.ReadAsync(buf); }
                                catch { break; }
                                if (n <= 0) break;
                                var req = Encoding.ASCII.GetString(buf, 0, n);
                                var lines = req.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                                if (lines.Length == 0) break;
                                var firstParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                                var method = firstParts[0];
                                var reqUri = firstParts.Length > 1 ? firstParts[1] : "";
                                var cseqLine = lines.FirstOrDefault(l => l.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase)) ?? "CSeq: 1";
                                var authLine = lines.FirstOrDefault(l => l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));

                                // Camera strictly requires target URI to be its own host:port, never 127.0.0.1:<relayPort>
                                if (!reqUri.StartsWith(expectedUriPrefix, StringComparison.Ordinal))
                                {
                                    var bad = Encoding.ASCII.GetBytes($"RTSP/1.0 400 Bad Request\r\n{cseqLine}\r\n\r\n");
                                    await stream.WriteAsync(bad);
                                    break;
                                }

                                if (method == "OPTIONS")
                                {
                                    var optOk = Encoding.ASCII.GetBytes($"RTSP/1.0 200 OK\r\n{cseqLine}\r\nPublic: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN\r\n\r\n");
                                    await stream.WriteAsync(optOk);
                                    continue;
                                }

                                var authValid = false;
                                if (authLine is not null)
                                {
                                    if (authMode == "basic")
                                    {
                                        var expectedB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{camUser}:{camPass}"));
                                        authValid = authLine.Contains($"Basic {expectedB64}", StringComparison.Ordinal);
                                    }
                                    else
                                    {
                                        authValid = authLine.Contains($"username=\"{camUser}\"", StringComparison.Ordinal)
                                                    && authLine.Contains($"uri=\"{reqUri}\"", StringComparison.Ordinal)
                                                    && authLine.Contains("response=\"", StringComparison.Ordinal);
                                    }
                                }

                                if (!authValid)
                                {
                                    var wwwAuth = authMode switch
                                    {
                                        "basic" => $"Basic realm=\"{realm}\"",
                                        "digest-md5-noqop" => $"Digest realm=\"{realm}\", nonce=\"{nonce}\"",
                                        "digest-sha256-qop" => $"Digest realm=\"{realm}\", nonce=\"{nonce}\", qop=\"auth\", algorithm=SHA-256",
                                        _ => $"Digest realm=\"{realm}\", nonce=\"{nonce}\", qop=\"auth\", algorithm=MD5",
                                    };
                                    var unauth = Encoding.ASCII.GetBytes($"RTSP/1.0 401 Unauthorized\r\n{cseqLine}\r\nWWW-Authenticate: {wwwAuth}\r\n\r\n");
                                    await stream.WriteAsync(unauth);
                                    await stream.FlushAsync();
                                    // Also test cameras that close the TCP connection after 401 on digest-md5-noqop
                                    if (authMode == "digest-md5-noqop")
                                    {
                                        try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                                        await Task.Delay(25);
                                        break;
                                    }
                                    continue;
                                }

                                if (method == "DESCRIBE")
                                {
                                    var sdp = "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=Cam\r\nt=0 0\r\n" +
                                              $"m=video 0 RTP/AVP 33\r\na=control:{expectedUriPrefix}/trackID=0\r\n";
                                    var sdpBytes = Encoding.ASCII.GetBytes(sdp);
                                    var descOk = Encoding.ASCII.GetBytes(
                                        $"RTSP/1.0 200 OK\r\n{cseqLine}\r\nContent-Base: {expectedUriPrefix}/\r\nContent-Type: application/sdp\r\nContent-Length: {sdpBytes.Length}\r\n\r\n");
                                    await stream.WriteAsync(descOk);
                                    await stream.WriteAsync(sdpBytes);
                                }
                                else if (method == "SETUP")
                                {
                                    var setupOk = Encoding.ASCII.GetBytes(
                                        $"RTSP/1.0 200 OK\r\n{cseqLine}\r\nTransport: RTP/AVP/TCP;unicast;interleaved=0-1\r\nSession: 12345678\r\n\r\n");
                                    await stream.WriteAsync(setupOk);
                                }
                                else if (method == "PLAY")
                                {
                                    var playOk = Encoding.ASCII.GetBytes($"RTSP/1.0 200 OK\r\n{cseqLine}\r\nSession: 12345678\r\n\r\n");
                                    await stream.WriteAsync(playOk);
                                    await stream.FlushAsync();
                                    if (tsVideoBytes.Length >= 188)
                                    {
                                        ushort seq = 1;
                                        uint ts = 9000;
                                        for (var round = 0; round < 8; round++)
                                        {
                                            for (var off = 0; off + 188 <= tsVideoBytes.Length; off += 188 * 7)
                                            {
                                                var chunkLen = Math.Min(188 * 7, tsVideoBytes.Length - off);
                                                var chunk = new byte[chunkLen];
                                                Buffer.BlockCopy(tsVideoBytes, off, chunk, 0, chunkLen);
                                                var pkt = BuildRtpInterleavedMp2tPacket(seq++, ts, chunk);
                                                ts += 3000;
                                                try { await stream.WriteAsync(pkt); }
                                                catch { break; }
                                            }
                                            await stream.FlushAsync();
                                            await Task.Delay(20);
                                        }
                                        await Task.Delay(250);
                                    }
                                    break;
                                }
                                else
                                {
                                    var ok = Encoding.ASCII.GetBytes($"RTSP/1.0 200 OK\r\n{cseqLine}\r\n\r\n");
                                    await stream.WriteAsync(ok);
                                }
                            }
                        }
                    });
                }
            });

            try
            {
                await NetworkGuard.WithTestHooksAsync(
                    resolver: (host, _) =>
                    {
                        if (host == "cam-lan-ok.local")
                            return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
                        return Task.FromResult<IPAddress[]>([IPAddress.Parse("198.18.99.1")]);
                    },
                    onDnsQuery: null,
                    onSocketConnect: null,
                    action: async () =>
                    {
                        var camUrl = $"rtsp://{camUser}:{camPass}@cam-lan-ok.local:{camPort}/stream1";
                        using var relay = await NetworkGuard.RtspLoopbackRelay.StartAsync(camUrl, allowInternet: false);
                        Assert.StartsWith("rtsp://127.0.0.1:", relay.LocalRtspUrl, StringComparison.Ordinal);
                        Assert.DoesNotContain(camUser, relay.LocalRtspUrl, StringComparison.Ordinal);
                        Assert.DoesNotContain(camPass, relay.LocalRtspUrl, StringComparison.Ordinal);

                        // Verify C# relay transparently handles 401 challenge + URI/SDP rewriting for unauthenticated loopback client
                        using (var clientSock = await NetworkGuard.ConnectSocketAsync("127.0.0.1", relay.LocalPort, allowInternet: false))
                        await using (var clientStream = NetworkGuard.WrapNetworkStream(clientSock, ownsSocket: true))
                        {
                            var descReq = Encoding.ASCII.GetBytes($"DESCRIBE {relay.LocalRtspUrl} RTSP/1.0\r\nCSeq: 2\r\nAccept: application/sdp\r\n\r\n");
                            await clientStream.WriteAsync(descReq);
                            await clientStream.FlushAsync();
                            var parsedMsg = await NetworkGuard.RtspLoopbackRelay.ReadRtspFrameOrMessageAsync(clientStream, CancellationToken.None);
                            Assert.NotNull(parsedMsg);
                            var respText = (parsedMsg!.Value.HeaderText ?? "") + "\r\n\r\n" + Encoding.UTF8.GetString(parsedMsg.Value.BodyBytes);
                            Assert.StartsWith("RTSP/1.0 200 OK", respText, StringComparison.Ordinal);
                            Assert.Contains($"Content-Base: {relay.LocalRtspUrl}/", respText, StringComparison.Ordinal);
                            Assert.Contains($"a=control:{relay.LocalRtspUrl}/trackID=0", respText, StringComparison.Ordinal);
                            Assert.DoesNotContain("cam-lan-ok.local", respText, StringComparison.Ordinal);
                        }

                        // For Digest (qop="auth") and Basic on Linux/macOS, also run real ffmpeg through FfmpegRun.Start and verify > 0 decoded JPEG frames!
                        if (!OperatingSystem.IsWindows() && authMode is "digest-md5-qop" or "basic")
                        {
                            var ffmpegPath = ToolProcess.Find("ffmpeg");
                            Assert.False(string.IsNullOrWhiteSpace(ffmpegPath), "ffmpeg must be installed for real RTSP Digest/Basic camera decode test.");
                            var decodedFrames = new List<byte[]>();
                            var frameTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);

                            using var run = FfmpegRun.Start(
                                ffmpegPath!,
                                new CameraSource { Id = $"cam-{authMode}", Kind = "rtsp", Url = camUrl, Fps = 10 },
                                frame =>
                                {
                                    lock (decodedFrames) decodedFrames.Add(frame);
                                    frameTcs.TrySetResult(frame);
                                },
                                allowInternet: () => false);

                            var finished = await Task.WhenAny(frameTcs.Task, Task.Delay(TimeSpan.FromSeconds(8)));
                            Assert.True(ReferenceEquals(frameTcs.Task, finished), $"Timed out waiting for JPEG frame in {authMode}; LastError={run.LastError}");
                            var firstFrame = await frameTcs.Task;
                            Assert.True(firstFrame.Length > 2 && firstFrame[0] == 0xFF && firstFrame[1] == 0xD8, $"Expected valid JPEG frame for {authMode}");
                            Assert.True(decodedFrames.Count > 0);
                        }
                    });
            }
            finally
            {
                camServer.Stop();
                await serverTask;
            }
        }
    }
}
