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
                _ => await GenerateClientCustomConfig(
                    node,
                    fileName,
                    node.CoreType == ECoreType.Xray
                        ? await GetCustomXrayRoutingItem(context.RoutingItem)
                        : null)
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

    private static async Task<RoutingItem?> GetCustomXrayRoutingItem(RoutingItem? activeRoutingItem)
    {
        try
        {
            // Custom Xray JSON always receives the built-in Iran Lite policy, independent
            // of the routing preset selected for ordinary profiles.
            var routingItems = await ConfigDbQuery.RoutingItems();
            var iranLiteRoutingItem = routingItems?.FirstOrDefault(item =>
                item.Enabled
                && !string.IsNullOrWhiteSpace(item.RuleSet)
                && string.Equals(item.Remarks, Global.IranLiteRoutingName, StringComparison.OrdinalIgnoreCase));
            if (iranLiteRoutingItem != null)
            {
                if (activeRoutingItem == null
                    || activeRoutingItem.Id == iranLiteRoutingItem.Id
                    || string.Equals(activeRoutingItem.Remarks, Global.IranLiteRoutingName, StringComparison.OrdinalIgnoreCase))
                {
                    return iranLiteRoutingItem;
                }

                // Keep specific rules from the user's selected profile (for example process
                // selectors and UDP/443 blocking), but discard its broad fallback so Iran Lite
                // can provide the final proxy rule after its Iranian DIRECT rules.
                var activeRules = JsonUtils.Deserialize<List<RulesItem>>(activeRoutingItem.RuleSet ?? string.Empty) ?? [];
                var iranLiteRules = JsonUtils.Deserialize<List<RulesItem>>(iranLiteRoutingItem.RuleSet) ?? [];
                var combinedRules = new List<RulesItem>();
                var seenRules = new HashSet<string>(StringComparer.Ordinal);

                foreach (var rule in activeRules.Where(rule => rule.Enabled && !IsGenericAppRoutingRule(rule))
                             .Concat(iranLiteRules.Where(rule => rule.Enabled)))
                {
                    var key = JsonUtils.Serialize(rule);
                    if (seenRules.Add(key))
                    {
                        combinedRules.Add(rule);
                    }
                }

                return new RoutingItem
                {
                    Id = iranLiteRoutingItem.Id,
                    Remarks = iranLiteRoutingItem.Remarks,
                    RuleSet = JsonUtils.Serialize(combinedRules),
                    DomainStrategy = iranLiteRoutingItem.DomainStrategy,
                    Enabled = true,
                };
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        // Older databases may not contain the bundled Iran Lite profile yet.
        // Retain the previous active-profile behavior as a safe compatibility fallback.
        return activeRoutingItem;
    }

    private static bool IsGenericAppRoutingRule(RulesItem rule)
    {
        var hasSpecificMatcher =
            rule.Domain is { Count: > 0 }
            || rule.Ip is { Count: > 0 }
            || rule.Process is { Count: > 0 }
            || rule.InboundTag is { Count: > 0 }
            || rule.Protocol is { Count: > 0 };
        if (hasSpecificMatcher)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.Port)
            && !string.Equals(rule.Port.Trim(), "0-65535", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var network = rule.Network?.Trim();
        return string.IsNullOrEmpty(network)
            || network.Split(',')
                .Select(value => value.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(["tcp", "udp"]);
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
                ApplyCustomXrayRoutingRules(fileName, routingItem);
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
            ret.Msg = ResUI.FailedGenDefaultConfiguration;
            return ret;
        }
    }


    private static void ApplyCustomXrayRoutingRules(string fileName, RoutingItem routingItem)
    {
        // Apply the active routing channel to custom Xray JSON as well as normal profiles.
        // This includes Iran Lite domain/IP destinations, not only process selectors.
        var appRules = JsonUtils.Deserialize<List<RulesItem>>(routingItem.RuleSet)?
            .Where(rule => rule.Enabled && rule.RuleType != ERuleType.DNS)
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
            Logging.SaveLog($"{_tag}: Custom Xray configuration has no tagged outbounds; routing rules were skipped.");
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
            var domains = appRule.Domain?
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? [];
            var ips = appRule.Ip?
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? [];
            var processes = appRule.Process?
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? [];

            var hasOtherMatcher =
                !string.IsNullOrWhiteSpace(appRule.Port)
                || !string.IsNullOrWhiteSpace(appRule.Network)
                || appRule.Protocol is { Count: > 0 }
                || appRule.InboundTag is { Count: > 0 };

            if (domains.Length == 0 && ips.Length == 0 && processes.Length == 0 && !hasOtherMatcher)
            {
                continue;
            }

            var requestedTag = appRule.OutboundTag;
            var outboundTag = !string.IsNullOrWhiteSpace(requestedTag) && outboundTags.Contains(requestedTag)
                ? requestedTag
                : fallbackTag;

            // Domain, IP and process selectors are emitted as separate Xray rules,
            // matching the normal profile generator's OR semantics.
            if (domains.Length > 0)
            {
                generatedRules.Add(CreateCustomXrayRule(appRule, outboundTag, domain: domains));
            }
            if (ips.Length > 0)
            {
                generatedRules.Add(CreateCustomXrayRule(appRule, outboundTag, ip: ips));
            }
            if (processes.Length > 0)
            {
                generatedRules.Add(CreateCustomXrayRule(appRule, outboundTag, process: processes));
            }

            // Preserve rules that match only by port/network/protocol/inboundTag.
            if (domains.Length == 0 && ips.Length == 0 && processes.Length == 0)
            {
                generatedRules.Add(CreateCustomXrayRule(appRule, outboundTag));
            }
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

    private static JsonObject CreateCustomXrayRule(
        RulesItem source,
        string outboundTag,
        IEnumerable<string>? domain = null,
        IEnumerable<string>? ip = null,
        IEnumerable<string>? process = null)
    {
        var rule = new JsonObject
        {
            ["type"] = "field",
            ["outboundTag"] = outboundTag,
        };

        if (domain != null)
        {
            rule["domain"] = CreateJsonStringArray(domain);
        }
        if (ip != null)
        {
            rule["ip"] = CreateJsonStringArray(ip);
        }
        if (process != null)
        {
            rule["process"] = CreateJsonStringArray(process);
        }
        if (!string.IsNullOrWhiteSpace(source.Port))
        {
            rule["port"] = source.Port;
        }
        if (!string.IsNullOrWhiteSpace(source.Network))
        {
            rule["network"] = source.Network;
        }
        if (source.Protocol is { Count: > 0 })
        {
            rule["protocol"] = CreateJsonStringArray(source.Protocol);
        }
        if (source.InboundTag is { Count: > 0 })
        {
            rule["inboundTag"] = CreateJsonStringArray(source.InboundTag);
        }

        return rule;
    }

    private static JsonArray CreateJsonStringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            var encoded = JsonEncodedText.Encode(value).ToString();
            array.Add(JsonNode.Parse($"\"{encoded}\""));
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
