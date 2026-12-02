using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Utils;
using System;
using System.Collections.Generic;
using System.IO;

namespace revit_mcp_plugin.Configuration
{
    public class ConfigurationManager
    {
        private readonly ILogger _logger;
        private readonly string _configPath;

        public FrameworkConfig Config { get; private set; }

        public ConfigurationManager(ILogger logger)
        {
            _logger = logger;
            _configPath = Path.Combine(StructuredLogger.GetAppDataRoot(), "commandRegistry.json");
        }

        public void LoadConfiguration()
        {
            Config = null;
            try
            {
                if (File.Exists(_configPath))
                {
                    string json = File.ReadAllText(_configPath);
                    Config = JsonConvert.DeserializeObject<FrameworkConfig>(json);
                }
                else
                {
                    string legacyPath = PathManager.GetCommandRegistryFilePath(createIfNotExists: false);
                    if (File.Exists(legacyPath))
                    {
                        string json = File.ReadAllText(legacyPath);
                        Config = JsonConvert.DeserializeObject<FrameworkConfig>(json);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to load configuration file: {0}", ex.Message);
            }

            if (Config == null)
                Config = new FrameworkConfig();

            if (Config.Commands == null || Config.Commands.Count == 0)
            {
                DiscoverDefaultCommandSets(PathManager.GetCommandsDirectoryPath());
            }
        }

        public void DiscoverDefaultCommandSets(string commandsRootDir)
        {
            Config ??= new FrameworkConfig();
            Config.Commands ??= new List<CommandConfig>();

            if (string.IsNullOrEmpty(commandsRootDir) || !Directory.Exists(commandsRootDir))
            {
                _logger.Warning("Commands directory not found: {0}", commandsRootDir ?? "");
                return;
            }

            foreach (string setDir in Directory.GetDirectories(commandsRootDir))
            {
                string dirName = Path.GetFileName(setDir);
                if (string.IsNullOrEmpty(dirName) || dirName.StartsWith("."))
                    continue;

                string commandJsonPath = Path.Combine(setDir, "command.json");
                if (!File.Exists(commandJsonPath))
                    continue;

                try
                {
                    JObject root = JObject.Parse(File.ReadAllText(commandJsonPath));
                    var commandsArr = root["commands"] as JArray;
                    if (commandsArr == null) continue;

                    foreach (var item in commandsArr)
                    {
                        string cmdName = item["commandName"]?.ToString();
                        string asmName = item["assemblyPath"]?.ToString();
                        string desc = item["description"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(cmdName) || string.IsNullOrWhiteSpace(asmName))
                            continue;

                        string relPath = Path.IsPathRooted(asmName)
                            ? asmName
                            : Path.Combine(dirName, "{VERSION}", asmName);

                        Config.Commands.Add(new CommandConfig
                        {
                            CommandName = cmdName,
                            AssemblyPath = relPath,
                            Enabled = true,
                            Description = desc
                        });
                    }

                    _logger.Info("Auto-discovered {0} commands from {1}", Config.Commands.Count, commandJsonPath);
                }
                catch (Exception ex)
                {
                    _logger.Error("Failed to parse command.json at {0}: {1}", commandJsonPath, ex.Message);
                }
            }
        }
    }
}
