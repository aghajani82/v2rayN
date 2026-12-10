namespace ServiceLib.Tests.Handler;

public class CoreConfigHandlerTests
{
    [Test]
    public async Task GenerateClientConfig_CustomProfileWithMissingSource_ShouldIncludeSourcePath()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"v2rayN-missing-{Guid.NewGuid():N}.json");
        var outputPath = Path.Combine(Path.GetTempPath(), $"v2rayN-output-{Guid.NewGuid():N}.json");
        var node = new ProfileItem
        {
            ConfigType = EConfigType.Custom,
            Address = sourcePath,
            Remarks = "missing custom config",
        };
        var context = new CoreConfigContext
        {
            Node = node,
            RunCoreType = ECoreType.Xray,
        };

        try
        {
            var result = await CoreConfigHandler.GenerateClientConfig(context, outputPath);

            await result.Success.Should().BeFalse();
            await result.Msg.Should().Contain(ResUI.FailedReadConfiguration);
            await result.Msg.Should().Contain(sourcePath);
            await File.Exists(outputPath).Should().BeFalse();
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Test]
    public async Task GenerateClientConfig_CustomXrayProfile_ShouldApplyProcessRulesBeforeCatchAllAndPreserveSettings()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"v2rayN-custom-{Guid.NewGuid():N}.json");
        var outputPath = Path.Combine(Path.GetTempPath(), $"v2rayN-output-{Guid.NewGuid():N}.json");
        const string customJson = """
            {
              "log": { "loglevel": "warning" },
              "dns": { "servers": ["1.1.1.1"] },
              "outbounds": [
                { "tag": "proxy", "protocol": "freedom" },
                { "tag": "direct", "protocol": "freedom" },
                { "tag": "block", "protocol": "blackhole" }
              ],
              "routing": {
                "domainStrategy": "IPIfNonMatch",
                "rules": [
                  { "type": "field", "domain": ["geosite:cn"], "outboundTag": "direct" },
                  { "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }
                ]
              }
            }
            """;
        await File.WriteAllTextAsync(sourcePath, customJson);

        await SeedIranLiteRoutingProfileAsync();

        var routingItem = new RoutingItem
        {
            RuleSet = JsonUtils.Serialize(new List<RulesItem>
            {
                new()
                {
                    Id = "app-direct",
                    Enabled = true,
                    Process = ["chrome.exe"],
                    OutboundTag = "direct",
                },
                new()
                {
                    Id = "app-fallback",
                    Enabled = true,
                    Process = ["firefox.exe"],
                    OutboundTag = "missing-outbound",
                },
            }),
        };
        var node = new ProfileItem
        {
            ConfigType = EConfigType.Custom,
            CoreType = ECoreType.Xray,
            Address = sourcePath,
            Remarks = "custom Xray profile",
        };
        var context = new CoreConfigContext
        {
            Node = node,
            RunCoreType = ECoreType.Xray,
            RoutingItem = routingItem,
        };

        try
        {
            var result = await CoreConfigHandler.GenerateClientConfig(context, outputPath);
            await result.Success.Should().BeTrue();

            var generated = JsonNode.Parse(await File.ReadAllTextAsync(outputPath))!;
            var routing = generated["routing"]!;
            await routing["domainStrategy"]!.GetValue<string>().Should().BeEqualTo("IPIfNonMatch");
            await generated["dns"]!["servers"]![0]!.GetValue<string>().Should().BeEqualTo("1.1.1.1");

            var rules = routing["rules"]!.AsArray();
            await rules[0]!["domain"]![0]!.GetValue<string>().Should().BeEqualTo("geosite:cn");
            await rules[1]!["process"]![0]!.GetValue<string>().Should().BeEqualTo("chrome.exe");
            await rules[1]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
            await rules[2]!["process"]![0]!.GetValue<string>().Should().BeEqualTo("firefox.exe");
            await rules[2]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("proxy");
            await rules[3]!["domain"]![0]!.GetValue<string>().Should().BeEqualTo("domain:ipmyp.ir");
            await rules[4]!["ip"]![0]!.GetValue<string>().Should().BeEqualTo("geoip:ir");
            await rules[5]!["port"]!.GetValue<string>().Should().BeEqualTo("0-65535");
            await rules[6]!["network"]!.GetValue<string>().Should().BeEqualTo("tcp,udp");
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(outputPath);
        }
    }

    [Test]
    public async Task GenerateClientConfig_CustomXrayProfile_ShouldApplyIranLiteDomainAndIpRulesBeforeCatchAll()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"v2rayN-iran-lite-{Guid.NewGuid():N}.json");
        var outputPath = Path.Combine(Path.GetTempPath(), $"v2rayN-output-{Guid.NewGuid():N}.json");
        const string customJson = """
            {
              "log": { "loglevel": "warning" },
              "dns": { "servers": ["1.1.1.1"] },
              "outbounds": [
                { "tag": "proxy", "protocol": "blackhole" },
                { "tag": "direct", "protocol": "freedom" },
                { "tag": "block", "protocol": "blackhole" }
              ],
              "routing": {
                "domainStrategy": "AsIs",
                "rules": [
                  { "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }
                ]
              }
            }
            """;
        await File.WriteAllTextAsync(sourcePath, customJson);

        await SeedIranLiteRoutingProfileAsync();

        // Simulate the user selecting Global: custom JSON must still receive Iran Lite.
        var activeGlobalRoutingItem = new RoutingItem
        {
            Id = "custom-json-global-routing-test",
            Remarks = "Global",
            IsActive = true,
            RuleSet = JsonUtils.Serialize(new List<RulesItem>
            {
                new()
                {
                    Id = "global-only-marker",
                    Enabled = true,
                    Domain = ["domain:global-only.example"],
                    OutboundTag = "direct",
                },
            }),
        };
        var node = new ProfileItem
        {
            ConfigType = EConfigType.Custom,
            CoreType = ECoreType.Xray,
            Address = sourcePath,
            Remarks = "custom Xray JSON subscription",
        };
        var context = new CoreConfigContext
        {
            Node = node,
            RunCoreType = ECoreType.Xray,
            RoutingItem = activeGlobalRoutingItem,
        };

        try
        {
            var result = await CoreConfigHandler.GenerateClientConfig(context, outputPath);
            await result.Success.Should().BeTrue();

            var generated = JsonNode.Parse(await File.ReadAllTextAsync(outputPath))!;
            var routing = generated["routing"]!;
            await routing["domainStrategy"]!.GetValue<string>().Should().BeEqualTo("AsIs");
            await generated["dns"]!["servers"]![0]!.GetValue<string>().Should().BeEqualTo("1.1.1.1");

            var rules = routing["rules"]!.AsArray();
            await rules[0]!["domain"]![0]!.GetValue<string>().Should().BeEqualTo("domain:global-only.example");
            await rules[0]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
            await rules[1]!["domain"]![0]!.GetValue<string>().Should().BeEqualTo("domain:ipmyp.ir");
            await rules[1]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
            await rules[2]!["ip"]![0]!.GetValue<string>().Should().BeEqualTo("geoip:ir");
            await rules[2]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
            await rules[3]!["port"]!.GetValue<string>().Should().BeEqualTo("0-65535");
            await rules[3]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("proxy");
            await rules[4]!["network"]!.GetValue<string>().Should().BeEqualTo("tcp,udp");
            await rules[4]!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("proxy");
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(outputPath);
        }
    }

    private static async Task SeedIranLiteRoutingProfileAsync()
    {
        TestDatabase.Initialize();
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        var iranLiteRoutingItem = new RoutingItem
        {
            Id = "custom-json-iran-lite-routing-test",
            Remarks = Global.IranLiteRoutingName,
            RuleSet = JsonUtils.Serialize(new List<RulesItem>
            {
                new()
                {
                    Id = "iran-lite-domains",
                    Enabled = true,
                    Domain = ["domain:ipmyp.ir", "domain:example.ir"],
                    OutboundTag = "direct",
                },
                new()
                {
                    Id = "iran-lite-ips",
                    Enabled = true,
                    Ip = ["geoip:ir", "1.2.3.0/24"],
                    OutboundTag = "direct",
                },
                new()
                {
                    Id = "iran-lite-proxy-fallback",
                    Enabled = true,
                    Port = "0-65535",
                    OutboundTag = "proxy",
                },
            }),
        };
        await SQLiteHelper.Instance.ReplaceAsync(iranLiteRoutingItem);
    }

}
