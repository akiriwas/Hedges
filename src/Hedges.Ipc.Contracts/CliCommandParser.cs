using System.Globalization;

namespace Hedges.Ipc.Contracts;

public sealed record ParsedCliCommand(
    string IpcMethod,
    bool LaunchHostIfStopped,
    bool JsonOutput,
    PortalCreateParams? PortalCreate = null,
    PortalCloseParams? PortalClose = null,
    NamedTargetParams? NamedTarget = null,
    StateToggleParams? StateToggle = null,
    RulesRunParams? RulesRun = null);

public sealed record CliParseResult(
    bool IsSuccess,
    ParsedCliCommand? Command,
    string? ErrorMessage,
    int ExitCode)
{
    public static CliParseResult Ok(ParsedCliCommand command) =>
        new(true, command, null, CliExitCodes.Success);

    public static CliParseResult Fail(string message, int exitCode = CliExitCodes.InvalidArguments) =>
        new(false, null, message, exitCode);
}

/// <summary>
/// Deterministic, zero-dependency CLI parser for FR-117..FR-119 supporting negative DIP coordinates (--x=-1920),
/// --launch, --json, --dry-run, and standardized exit codes.
/// </summary>
public static class CliCommandParser
{
    public static CliParseResult Parse(IReadOnlyList<string> args)
    {
        if (args is null || args.Count == 0)
        {
            return CliParseResult.Fail("No command specified. Expected: portal | layout | profile | privacy | quickhide | peek | rules.");
        }

        // Extract global flags (--launch, --json) while preserving positional & option arguments.
        var launch = false;
        var json = false;
        var filtered = new List<string>(args.Count);

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (token.Equals("--launch", StringComparison.OrdinalIgnoreCase))
            {
                launch = true;
            }
            else if (token.Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
            }
            else
            {
                filtered.Add(token);
            }
        }

        if (filtered.Count == 0)
        {
            return CliParseResult.Fail("Missing command verb.");
        }

        var group = filtered[0].ToLowerInvariant();
        return group switch
        {
            "portal" => ParsePortal(filtered, launch, json),
            "layout" => ParseNamedGroup(filtered, IpcMethods.LayoutApply, IpcMethods.LayoutList, "layout", launch, json),
            "profile" => ParseNamedGroup(filtered, IpcMethods.ProfileApply, IpcMethods.ProfileList, "profile", launch, json),
            "privacy" => ParseStateToggle(filtered, IpcMethods.StatePrivacy, "privacy", launch, json),
            "quickhide" => ParseStateToggle(filtered, IpcMethods.StateQuickHide, "quickhide", launch, json),
            "peek" => filtered.Count == 1
                ? CliParseResult.Ok(new ParsedCliCommand(IpcMethods.StatePeek, launch, json))
                : CliParseResult.Fail("'peek' does not accept positional arguments."),
            "rules" => ParseRules(filtered, launch, json),
            _ => CliParseResult.Fail($"Unknown command '{filtered[0]}'.")
        };
    }

    private static CliParseResult ParsePortal(List<string> args, bool launch, bool json)
    {
        if (args.Count < 2)
        {
            return CliParseResult.Fail("Expected subcommand for 'portal': create | list | close.");
        }

        var sub = args[1].ToLowerInvariant();
        return sub switch
        {
            "list" => args.Count == 2
                ? CliParseResult.Ok(new ParsedCliCommand(IpcMethods.PortalList, launch, json))
                : CliParseResult.Fail("'portal list' does not accept extra arguments."),
            "create" => ParsePortalCreate(args, launch, json),
            "close" => ParsePortalClose(args, launch, json),
            _ => CliParseResult.Fail($"Unknown 'portal' subcommand '{args[1]}'.")
        };
    }

    private static CliParseResult ParsePortalCreate(List<string> args, bool launch, bool json)
    {
        string? path = null;
        string? monitor = null;
        int? x = null, y = null, width = null, height = null;
        var createDir = false;

        for (var i = 2; i < args.Count; i++)
        {
            var (name, inlineValue) = SplitOption(args[i]);
            switch (name.ToLowerInvariant())
            {
                case "--path" or "-p":
                    if (!TryReadOptionValue(args, ref i, inlineValue, out var pathVal))
                        return CliParseResult.Fail("Missing value for --path.");
                    path = pathVal;
                    break;
                case "--monitor":
                    if (!TryReadOptionValue(args, ref i, inlineValue, out var monVal))
                        return CliParseResult.Fail("Missing value for --monitor.");
                    monitor = monVal;
                    break;
                case "--x" or "-x":
                    if (!TryReadIntOption(args, ref i, inlineValue, "--x", out var xVal, out var xErr))
                        return CliParseResult.Fail(xErr!);
                    x = xVal;
                    break;
                case "--y" or "-y":
                    if (!TryReadIntOption(args, ref i, inlineValue, "--y", out var yVal, out var yErr))
                        return CliParseResult.Fail(yErr!);
                    y = yVal;
                    break;
                case "--width" or "-w":
                    if (!TryReadIntOption(args, ref i, inlineValue, "--width", out var wVal, out var wErr))
                        return CliParseResult.Fail(wErr!);
                    if (wVal < 160)
                        return CliParseResult.Fail("--width must be >= 160 DIPs (FR-003).");
                    width = wVal;
                    break;
                case "--height" or "-h":
                    if (!TryReadIntOption(args, ref i, inlineValue, "--height", out var hVal, out var hErr))
                        return CliParseResult.Fail(hErr!);
                    if (hVal < 120)
                        return CliParseResult.Fail("--height must be >= 120 DIPs (FR-003).");
                    height = hVal;
                    break;
                case "--create-dir" or "-c":
                    createDir = true;
                    break;
                default:
                    return CliParseResult.Fail($"Unknown option '{args[i]}' for 'portal create'.");
            }
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return CliParseResult.Fail("'portal create' requires --path <dir>.");
        }

        return CliParseResult.Ok(new ParsedCliCommand(
            IpcMethods.PortalCreate,
            launch,
            json,
            PortalCreate: new PortalCreateParams(path, monitor, x, y, width, height, createDir)));
    }

    private static CliParseResult ParsePortalClose(List<string> args, bool launch, bool json)
    {
        Guid? id = null;
        string? path = null;

        for (var i = 2; i < args.Count; i++)
        {
            var (name, inlineValue) = SplitOption(args[i]);
            switch (name.ToLowerInvariant())
            {
                case "--id":
                    if (!TryReadOptionValue(args, ref i, inlineValue, out var idRaw) || !Guid.TryParse(idRaw, out var parsedId))
                        return CliParseResult.Fail("Invalid or missing GUID for --id.");
                    id = parsedId;
                    break;
                case "--path" or "-p":
                    if (!TryReadOptionValue(args, ref i, inlineValue, out var pVal))
                        return CliParseResult.Fail("Missing value for --path.");
                    path = pVal;
                    break;
                default:
                    return CliParseResult.Fail($"Unknown option '{args[i]}' for 'portal close'.");
            }
        }

        if ((id is null && string.IsNullOrWhiteSpace(path)) || (id is not null && !string.IsNullOrWhiteSpace(path)))
        {
            return CliParseResult.Fail("'portal close' requires exactly one of --id <uuid> or --path <dir>.");
        }

        return CliParseResult.Ok(new ParsedCliCommand(
            IpcMethods.PortalClose,
            launch,
            json,
            PortalClose: new PortalCloseParams(id, path)));
    }

    private static CliParseResult ParseNamedGroup(
        List<string> args,
        string applyMethod,
        string listMethod,
        string groupName,
        bool launch,
        bool json)
    {
        if (args.Count < 2)
        {
            return CliParseResult.Fail($"Expected subcommand for '{groupName}': apply | list.");
        }

        var sub = args[1].ToLowerInvariant();
        if (sub == "list")
        {
            return args.Count == 2
                ? CliParseResult.Ok(new ParsedCliCommand(listMethod, launch, json))
                : CliParseResult.Fail($"'{groupName} list' does not accept extra arguments.");
        }

        if (sub == "apply")
        {
            if (args.Count != 3 || string.IsNullOrWhiteSpace(args[2]))
            {
                return CliParseResult.Fail($"'{groupName} apply' requires a single <name> argument.");
            }

            return CliParseResult.Ok(new ParsedCliCommand(
                applyMethod,
                launch,
                json,
                NamedTarget: new NamedTargetParams(args[2])));
        }

        return CliParseResult.Fail($"Unknown '{groupName}' subcommand '{args[1]}'.");
    }

    private static CliParseResult ParseStateToggle(List<string> args, string method, string verb, bool launch, bool json)
    {
        if (args.Count != 2)
        {
            return CliParseResult.Fail($"'{verb}' requires exactly one action: on | off | toggle.");
        }

        var action = args[1].ToLowerInvariant();
        if (action is not ("on" or "off" or "toggle"))
        {
            return CliParseResult.Fail($"Invalid action '{args[1]}' for '{verb}'. Expected: on | off | toggle.");
        }

        return CliParseResult.Ok(new ParsedCliCommand(method, launch, json, StateToggle: new StateToggleParams(action)));
    }

    private static CliParseResult ParseRules(List<string> args, bool launch, bool json)
    {
        if (args.Count < 2 || !args[1].Equals("run", StringComparison.OrdinalIgnoreCase))
        {
            return CliParseResult.Fail("Expected 'rules run [--dry-run]'.");
        }

        var dryRun = false;
        for (var i = 2; i < args.Count; i++)
        {
            if (args[i].Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else
            {
                return CliParseResult.Fail($"Unknown option '{args[i]}' for 'rules run'.");
            }
        }

        return CliParseResult.Ok(new ParsedCliCommand(IpcMethods.RulesRun, launch, json, RulesRun: new RulesRunParams(dryRun)));
    }

    private static (string Name, string? InlineValue) SplitOption(string token)
    {
        var eqIndex = token.IndexOf('=');
        return eqIndex > 0
            ? (token[..eqIndex], token[(eqIndex + 1)..])
            : (token, null);
    }

    private static bool TryReadOptionValue(List<string> args, ref int index, string? inlineValue, out string value)
    {
        if (inlineValue is not null)
        {
            value = inlineValue;
            return true;
        }

        if (index + 1 >= args.Count)
        {
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return true;
    }

    private static bool TryReadIntOption(
        List<string> args,
        ref int index,
        string? inlineValue,
        string optionName,
        out int value,
        out string? error)
    {
        if (!TryReadOptionValue(args, ref index, inlineValue, out var raw))
        {
            value = 0;
            error = $"Missing integer value for {optionName}.";
            return false;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            error = $"Invalid integer '{raw}' for {optionName}.";
            return false;
        }

        error = null;
        return true;
    }
}
