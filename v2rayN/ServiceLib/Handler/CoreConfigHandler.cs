namespace ServiceLib.Handler;

/// <summary>
/// Core configuration file processing class
/// </summary>
public static class CoreConfigHandler
{
    private static readonly string _tag = "CoreConfigHandler";

    public static async Task<RetResult> GenerateClientConfig(CoreConfigContext context, string? fileName)
    {
        var config = ConfigTextHandler.Config;
        var result = new RetResult();
        var node = context.Node;

        if (node.ConfigType == EConfigType.Custom)
        {
            result = node.CoreType switch
            {
                ECoreType.mihomo => await new CoreConfigClashService(config, context.IsTunEnabled).GenerateClientCustomConfig(node, fileName),
                _ => await GenerateClientCustomConfig(node, fileName, node.CoreType == ECoreType.Xray ? context.RoutingItem : null)
            };
        }
        else if (context.RunCoreType == ECoreType.sing_box)
        {
            result = new CoreConfigSingboxService(context).GenerateClientConfigContent();
        }
        else
        {
            result = new CoreConfigV2rayService(context).GenerateClientConfigContent();
        }
        if (result.Success != true)
        {
            return result;
        }
        if (fileName.IsNotEmpty() && result.Data != null)
        {
            await File.WriteAllTextAsync(fileName, result.Data.ToString());
        }

        return result;
    }

    private static async Task<RetResult> GenerateClientCustomConfig(ProfileItem node, string? fileName, RoutingItem? routingItem)
    {
        var ret = new RetResult();
        try
        {
            if (node == null || fileName is null)
            {
                ret.Msg = ResUI.CheckServerSettings;
                return ret;
            }

            if (File.Exists(fileName))
            {
                File.SetAttributes(fileName, FileAttributes.Normal); //If the file has a read-only attribute, direct deletion will fail
                File.Delete(fileName);
            }

            var addressFileName = node.Address;
            if (!File.Exists(addressFileName))
            {
                addressFileName = Utils.GetConfigPath(addressFileName);
            }
            if (!File.Exists(addressFileName))
            {
                var message = $"{ResUI.FailedReadConfiguration}: {addressFileName}";
                Logging.SaveLog($"{_tag}: {message}");
                ret.Msg = message;
                return ret;
            }
            File.Copy(addressFileName, fileName);
            File.SetAttributes(fileName, FileAttributes.Normal); //Copy will keep the attributes of addressFileName, so we need to add write permissions to fileName just in case of addressFileName is a read-only file.

            if (routingItem != null)
            {
                ApplyCustomXrayProcessRules(fileName, routingItem);
            }

            //check again
            if (!File.Exists(fileName))
            {
                var message = $"{ResUI.FailedReadConfiguration}: {fileName}";
                Logging.SaveLog($"{_tag}: {message}");
                ret.Msg = message;
                return ret;
            }

            ret.Msg = string.Format(ResUI.SuccessfulConfiguration, "");
            ret.Success = true;
            return await Task.FromResult(ret);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            ret.Msg = $"{ResUI.FailedGenDefaultConfiguration}: {ex.Message}";
            return ret;
        }
    }


    private static void ApplyCustomXrayProcessRules(string fileName, RoutingItem routingItem)
    {
        var appRules = JsonUtils.Deserialize<List<RulesItem>>(routingItem.RuleSet)?
            .Where(rule => rule.Enabled && rule.RuleType != ERuleType.DNS && rule.Process is { Count: > 0 })
            .ToList() ?? [];
        if (appRules.Count == 0)
        {
            return;
        }

        var root = JsonNode.Parse(File.ReadAllText(fileName)) as JsonObject
            ?? throw new InvalidDataException("Custom Xray configuration must be a JSON object.");

        var outbounds = root["outbounds"] as JsonArray;
        var outboundTags = outbounds?
            .OfType<JsonObject>()
            .Select(outbound => ReadJsonString(outbound["tag"]))
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag!)
            .ToHashSet(StringComparer.Ordinal) ?? [];

        if (outboundTags.Count == 0)
        {
            Logging.SaveLog($"{_tag}: Custom Xray configuration has no tagged outbounds; app routing was skipped.");
            return;
        }

        var routing = root["routing"] as JsonObject;
        if (routing == null)
        {
            routing = new JsonObject();
            root["routing"] = routing;
        }

        var rules = routing["rules"] as JsonArray;
        if (rules == null)
        {
            rules = new JsonArray();
            routing["rules"] = rules;
        }

        var fallbackTag = outboundTags.Contains(Global.ProxyTag)
            ? Global.ProxyTag
            : rules
                .OfType<JsonObject>()
                .Select(rule => ReadJsonString(rule["outboundTag"]))
                .FirstOrDefault(tag => !string.IsNullOrWhiteSpace(tag) && outboundTags.Contains(tag))
              ?? outboundTags.First();

        var generatedRules = new List<JsonObject>();
        foreach (var appRule in appRules)
        {
            var processes = appRule.Process!
                .Where(process => !string.IsNullOrWhiteSpace(process))
                .Select(process => process.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (processes.Count == 0)
            {
                continue;
            }

            var requestedTag = appRule.OutboundTag;
            var outboundTag = !string.IsNullOrWhiteSpace(requestedTag) && outboundTags.Contains(requestedTag)
                ? requestedTag
                : fallbackTag;

            var processRule = new JsonObject
            {
                ["type"] = "field",
                ["process"] = CreateJsonStringArray(processes),
                ["outboundTag"] = outboundTag,
            };

            if (!string.IsNullOrWhiteSpace(appRule.Port))
            {
                processRule["port"] = appRule.Port;
            }
            if (!string.IsNullOrWhiteSpace(appRule.Network))
            {
                processRule["network"] = appRule.Network;
            }
            if (appRule.Protocol is { Count: > 0 })
            {
                processRule["protocol"] = CreateJsonStringArray(appRule.Protocol);
            }
            if (appRule.InboundTag is { Count: > 0 })
            {
                processRule["inboundTag"] = CreateJsonStringArray(appRule.InboundTag);
            }

            generatedRules.Add(processRule);
        }

        if (generatedRules.Count == 0)
        {
            return;
        }

        var insertAt = rules.Count;
        for (var index = 0; index < rules.Count; index++)
        {
            if (IsCustomXrayCatchAllRule(rules[index]))
            {
                insertAt = index;
                break;
            }
        }

        foreach (var generatedRule in generatedRules)
        {
            rules.Insert(insertAt++, generatedRule);
        }

        File.WriteAllText(fileName, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }


    private static JsonArray CreateJsonStringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            var encoded = JsonEncodedText.Encode(value).ToString();
            array.Add(JsonNode.Parse($"\\\"{encoded}\\\""));
        }

        return array;
    }

    private static bool IsCustomXrayCatchAllRule(JsonNode? node)
    {
        if (node is not JsonObject rule)
        {
            return false;
        }

        var hasOtherMatcher = new[] { "domain", "ip", "port", "source", "user", "protocol", "inboundTag", "process", "attrs" }
            .Any(property => rule[property] != null);
        if (hasOtherMatcher)
        {
            return false;
        }

        var network = ReadJsonString(rule["network"]);
        return network == null
            || network.Split(',')
                .Select(value => value.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(["tcp", "udp"]);
    }

    private static string? ReadJsonString(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var result)
            ? result
            : null;
    }

    public static async Task<RetResult> GenerateClientSpeedtestConfig(Config config, string fileName, List<ServerTestItem> selecteds, ECoreType coreType)
    {
        var result = new RetResult();
        var dummyNode = new ProfileItem
        {
            CoreType = coreType
        };
        var builderResult = await CoreConfigContextBuilder.Build(config, dummyNode);
        var context = builderResult.Context;
        foreach (var testItem in selecteds)
        {
            var node = testItem.Profile;
            var (actNode, _) = await CoreConfigContextBuilder.ResolveNodeAsync(context, node, true);
            if (node.IndexId == actNode.IndexId)
            {
                continue;
            }
            context.ServerTestItemMap[node.IndexId] = actNode.IndexId;
        }
        if (coreType == ECoreType.sing_box)
        {
            result = new CoreConfigSingboxService(context).GenerateClientSpeedtestConfig(selecteds);
        }
        else if (coreType == ECoreType.Xray)
        {
            result = new CoreConfigV2rayService(context).GenerateClientSpeedtestConfig(selecteds);
        }
        if (result.Success != true)
        {
            return result;
        }
        await File.WriteAllTextAsync(fileName, result.Data.ToString());
        return result;
    }

    public static async Task<RetResult> GenerateClientSpeedtestConfig(Config config, CoreConfigContext context, ServerTestItem testItem, string fileName)
    {
        var result = new RetResult();
        var initPort = AppManager.Instance.GetLocalPort(EInboundProtocol.speedtest);
        var port = Utils.GetFreePort(initPort + testItem.QueueNum);
        testItem.Port = port;

        if (context.RunCoreType == ECoreType.sing_box)
        {
            result = new CoreConfigSingboxService(context).GenerateClientSpeedtestConfig(port);
        }
        else
        {
            result = new CoreConfigV2rayService(context).GenerateClientSpeedtestConfig(port);
        }
        if (result.Success != true)
        {
            return result;
        }

        await File.WriteAllTextAsync(fileName, result.Data.ToString());
        return result;
    }
}
