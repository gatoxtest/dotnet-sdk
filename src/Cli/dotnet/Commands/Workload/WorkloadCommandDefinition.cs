// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.DotNet.Cli.CommandLine;
using Microsoft.DotNet.Cli.Commands.Workload.Clean;
using Microsoft.DotNet.Cli.Commands.Workload.Config;
using Microsoft.DotNet.Cli.Commands.Workload.Elevate;
using Microsoft.DotNet.Cli.Commands.Workload.History;
using Microsoft.DotNet.Cli.Commands.Workload.Install;
using Microsoft.DotNet.Cli.Commands.Workload.List;
using Microsoft.DotNet.Cli.Commands.Workload.Repair;
using Microsoft.DotNet.Cli.Commands.Workload.Restore;
using Microsoft.DotNet.Cli.Commands.Workload.Search;
using Microsoft.DotNet.Cli.Commands.Workload.Uninstall;
using Microsoft.DotNet.Cli.Commands.Workload.Update;
using Microsoft.DotNet.Cli.Extensions;
using Microsoft.DotNet.Cli.Utils;
using Microsoft.NET.Sdk.WorkloadManifestReader;
using Microsoft.TemplateEngine.Cli.Commands;
using Command = System.CommandLine.Command;
using IReporter = Microsoft.DotNet.Cli.Utils.IReporter;

namespace Microsoft.DotNet.Cli.Commands.Workload;

internal static class WorkloadCommandDefinition
{
    public static readonly string DocsLink = "https://aka.ms/dotnet-workload";
    public static readonly Option<bool> InfoOption = new("--info")
    {
        Description = CliCommandStrings.WorkloadInfoDescription,
        Arity = ArgumentArity.Zero,
        Action = new ShowWorkloadsInfoAction()
    };

    public static readonly Option<bool> VersionOption = new("--version")
    {
        Description = CliCommandStrings.WorkloadVersionDescription,
        Arity = ArgumentArity.Zero,
        Action = new ShowWorkloadsVersionOption()
    };

    internal static string GetWorkloadsVersion(WorkloadInfoHelper? workloadInfoHelper = null)
    {
        workloadInfoHelper ??= new WorkloadInfoHelper(false);

        var versionInfo = workloadInfoHelper.ManifestProvider.GetWorkloadVersion();

        // The explicit space here is intentional, as it's easy to miss in localization and crucial for parsing
        return versionInfo.Version + (versionInfo.IsInstalled ? string.Empty : ' ' + CliCommandStrings.WorkloadVersionNotInstalledShort);
    }

    internal static void ShowWorkloadsInfo(ParseResult? parseResult = null, WorkloadInfoHelper? workloadInfoHelper = null, IReporter? reporter = null, string? dotnetDir = null, bool showVersion = true)
    {
        workloadInfoHelper ??= new WorkloadInfoHelper(parseResult != null ? parseResult.HasOption(SharedOptions.InteractiveOption) : false);
        reporter ??= Reporter.Output;
        var versionInfo = workloadInfoHelper.ManifestProvider.GetWorkloadVersion();

        void WriteUpdateModeAndAnyError(string indent = "")
        {
            var useWorkloadSets = InstallStateContents.FromPath(Path.Combine(WorkloadInstallType.GetInstallStateFolder(workloadInfoHelper._currentSdkFeatureBand, workloadInfoHelper.UserLocalPath), "default.json")).ShouldUseWorkloadSets();
            var configurationMessage = useWorkloadSets
                ? CliCommandStrings.WorkloadManifestInstallationConfigurationWorkloadSets
                : CliCommandStrings.WorkloadManifestInstallationConfigurationLooseManifests;
            reporter.WriteLine(indent + configurationMessage);

            if (!versionInfo.IsInstalled)
            {
                reporter.WriteLine(indent + string.Format(CliCommandStrings.WorkloadSetFromGlobalJsonNotInstalled, versionInfo.Version, versionInfo.GlobalJsonPath));
            }
            else if (versionInfo.WorkloadSetsEnabledWithoutWorkloadSet)
            {
                reporter.WriteLine(indent + CliCommandStrings.ShouldInstallAWorkloadSet);
            }
        }

        if (showVersion)
        {
            reporter.WriteLine($" Workload version: {GetWorkloadsVersion()}");

            WriteUpdateModeAndAnyError(indent: " ");
            reporter.WriteLine();
        }

        if (versionInfo.IsInstalled)
        {
            var installedList = workloadInfoHelper.InstalledSdkWorkloadIds;
            var installedWorkloads = workloadInfoHelper.AddInstalledVsWorkloads(installedList);
            var dotnetPath = dotnetDir ?? Path.GetDirectoryName(Environment.ProcessPath);

            if (installedWorkloads.Count == 0)
            {
                reporter.WriteLine(CliCommandStrings.NoWorkloadsInstalledInfoWarning);
            }
            else
            {
                var manifestInfoDict = workloadInfoHelper.WorkloadResolver.GetInstalledManifests().ToDictionary(info => info.Id, StringComparer.OrdinalIgnoreCase);

                foreach (var workload in installedWorkloads.AsEnumerable())
                {
                    var workloadManifest = workloadInfoHelper.WorkloadResolver.GetManifestFromWorkload(new WorkloadId(workload.Key));
                    var workloadFeatureBand = manifestInfoDict[workloadManifest.Id].ManifestFeatureBand;

                    const int align = 10;
                    const string separator = "   ";

                    reporter.WriteLine($" [{workload.Key}]");

                    reporter.Write($"{separator}{CliCommandStrings.WorkloadSourceColumn}:");
                    reporter.WriteLine($" {workload.Value,align}");

                    reporter.Write($"{separator}{CliCommandStrings.WorkloadManifestVersionColumn}:");
                    reporter.WriteLine($"    {workloadManifest.Version + '/' + workloadFeatureBand,align}");

                    reporter.Write($"{separator}{CliCommandStrings.WorkloadManifestPathColumn}:");
                    reporter.WriteLine($"       {workloadManifest.ManifestPath,align}");

                    reporter.Write($"{separator}{CliCommandStrings.WorkloadInstallTypeColumn}:");
                    reporter.WriteLine($"       {WorkloadInstallType.GetWorkloadInstallType(new SdkFeatureBand(Product.Version), dotnetPath).ToString(),align}"
                    );

                    PrintWorkloadDependencies(workloadManifest.ManifestPath, separator, reporter);

                    reporter.WriteLine("");
                }
            }
        }

        if (!showVersion)
        {
            WriteUpdateModeAndAnyError();
        }
    }

    private static void PrintWorkloadDependencies(string manifestPath, string separator, IReporter reporter)
    {
        var manifestDir = Path.GetDirectoryName(manifestPath);
        if (manifestDir == null)
        {
            return;
        }

        var dependenciesPath = Path.Combine(manifestDir, "WorkloadDependencies.json");
        if (!File.Exists(dependenciesPath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(dependenciesPath);
            using var doc = JsonDocument.Parse(json);

            // The root object has workload manifest IDs as keys (e.g., "microsoft.net.sdk.android")
            foreach (var manifestEntry in doc.RootElement.EnumerateObject())
            {
                // Each manifest entry contains dependency categories (e.g., "workload", "jdk", "androidsdk")
                foreach (var category in manifestEntry.Value.EnumerateObject())
                {
                    // Skip the "workload" category as it's metadata, not a dependency
                    if (category.Name.Equals("workload", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    reporter.WriteLine($"{separator}{CliCommandStrings.WorkloadDependenciesColumn} ({category.Name}):");
                    PrintDependencyCategory(category.Value, separator + "   ", reporter);
                }
            }
        }
        catch (JsonException)
        {
            // Silently ignore malformed JSON
        }
        catch (IOException)
        {
            // Silently ignore file read errors
        }
    }

    private static void PrintDependencyCategory(JsonElement category, string indent, IReporter reporter)
    {
        foreach (var prop in category.EnumerateObject())
        {
            if (prop.Name.Equals("packages", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
            {
                // Handle package arrays (e.g., androidsdk packages)
                foreach (var package in prop.Value.EnumerateArray())
                {
                    PrintPackageInfo(package, indent, reporter);
                }
            }
            else
            {
                // Handle simple properties like "version", "recommendedVersion"
                var value = GetJsonValueAsString(prop.Value);
                if (!string.IsNullOrEmpty(value))
                {
                    reporter.WriteLine($"{indent}{prop.Name}: {value}");
                }
            }
        }
    }

    private static void PrintPackageInfo(JsonElement package, string indent, IReporter reporter)
    {
        string? desc = null;
        string? id = null;
        string? optional = null;
        string? recommendedVersion = null;

        foreach (var prop in package.EnumerateObject())
        {
            switch (prop.Name.ToLowerInvariant())
            {
                case "desc":
                    desc = prop.Value.GetString();
                    break;
                case "optional":
                    optional = prop.Value.GetString();
                    break;
                case "sdkpackage":
                    foreach (var sdkProp in prop.Value.EnumerateObject())
                    {
                        if (sdkProp.Name.Equals("id", StringComparison.OrdinalIgnoreCase))
                        {
                            id = GetJsonValueAsString(sdkProp.Value);
                        }
                        else if (sdkProp.Name.Equals("recommendedVersion", StringComparison.OrdinalIgnoreCase))
                        {
                            recommendedVersion = sdkProp.Value.GetString();
                        }
                    }
                    break;
            }
        }

        if (!string.IsNullOrEmpty(desc))
        {
            var optionalText = optional == "true" ? " (optional)" : "";
            reporter.WriteLine($"{indent}- {desc}{optionalText}");
            if (!string.IsNullOrEmpty(id))
            {
                reporter.WriteLine($"{indent}    ID: {id}");
            }
            if (!string.IsNullOrEmpty(recommendedVersion))
            {
                reporter.WriteLine($"{indent}    Recommended Version: {recommendedVersion}");
            }
        }
    }

    private static string? GetJsonValueAsString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Object => GetPlatformSpecificId(element),
            _ => null
        };
    }

    private static string? GetPlatformSpecificId(JsonElement element)
    {
        // Handle platform-specific IDs like:
        // "id": { "win-x64": "...", "mac-arm64": "...", ... }
        var rid = RuntimeInformation.RuntimeIdentifier;

        // Try exact match first
        if (element.TryGetProperty(rid, out var exactMatch))
        {
            return exactMatch.GetString();
        }

        // Try matching by OS and architecture
        var osArch = GetCurrentOsArch();
        if (osArch != null && element.TryGetProperty(osArch, out var osArchMatch))
        {
            return osArchMatch.GetString();
        }

        // Fall back to first available
        foreach (var prop in element.EnumerateObject())
        {
            return $"{prop.Value.GetString()} ({prop.Name})";
        }

        return null;
    }

    private static string? GetCurrentOsArch()
    {
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => null
        };

        if (arch == null) return null;

        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        if (OperatingSystem.IsMacOS()) return $"mac-{arch}";
        if (OperatingSystem.IsLinux()) return $"linux-{arch}";

        return null;
    }

    public static Command Create()
    {
        Command command = new("workload", CliCommandStrings.WorkloadCommandDescription)
        {
            DocsLink = DocsLink
        };

        command.Subcommands.Add(WorkloadInstallCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadUpdateCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadListCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadSearchCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadUninstallCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadRepairCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadRestoreCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadCleanCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadElevateCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadConfigCommandParser.GetCommand());
        command.Subcommands.Add(WorkloadHistoryCommandParser.GetCommand());

        command.Options.Add(InfoOption);
        command.Options.Add(VersionOption);

        command.Validators.Add(commandResult =>
        {
            if (commandResult.HasOption(InfoOption) && commandResult.HasOption(VersionOption) && !commandResult.Children.Any(child => child is System.CommandLine.Parsing.CommandResult))
            {
                commandResult.AddError(CliStrings.RequiredCommandNotPassed);
            }
        });

        return command;
    }

    private class ShowWorkloadsInfoAction : SynchronousCommandLineAction
    {
        public override bool Terminating => true;

        public override int Invoke(ParseResult parseResult)
        {
            ShowWorkloadsInfo(parseResult);
            Reporter.Output.WriteLine(string.Empty);
            return 0;
        }
    }

    private class ShowWorkloadsVersionOption : SynchronousCommandLineAction
    {
        public override bool Terminating => true;

        public override int Invoke(ParseResult parseResult)
        {
            Reporter.Output.WriteLine(GetWorkloadsVersion());
            Reporter.Output.WriteLine(string.Empty);
            return 0;
        }
    }
}
