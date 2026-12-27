# Bedrock dedicated server: Playit transport compatibility

PocketMC's automatic and existing-tunnel matching flow uses the legacy Minecraft Bedrock UDP tunnel type, which assumes RakNet. BDS's NetherNet transport requires a different Playit tunnel and compatible signaling/configuration. A working local UDP bind or an allocated public address is not proof that a client can join.

* Confirm the installed BDS version and its active `server.properties`. PocketMC only treats an explicit `transport=raknet` setting as confirmation for the legacy workflow. Missing/unreadable/unknown values are not interpreted as RakNet; newer BDS versions use NetherNet by default. If the server build supports RakNet, the operator can configure it explicitly and restart; PocketMC never rewrites this property.
* For NetherNet, use Playit's official [WaterdogPE setup guide](https://playit.gg/support/minecraft-bedrock-nethernet/). Follow the guide and firewall/isolation requirements carefully. Configure the public address manually in PocketMC with automatic tunnel creation disabled after testing the external setup. PocketMC does not provision WaterdogPE or integrate NetherNet signaling.
* Playit agent 2.0.3 added the `nethernet-with-signaling` tunnel type; [the 2.1.0 release](https://github.com/playit-cloud/playit-agent/releases/tag/v2.1.0) follows it. The existence of this tunnel type does not establish a compatible automated provisioning contract for PocketMC. See [Playit agent releases](https://github.com/playit-cloud/playit-agent/releases) and the support guide.
* [Minecraft Bedrock 1.26.50 update notes](https://learn.microsoft.com/en-us/minecraft/creator/documents/update1.26.50) confirm NetherNet is now the dedicated server's default. The [26.60 changelog](https://feedback.minecraft.net/hc/en-us/articles/49852828563853-Minecraft-Bedrock-Edition-26-60-Changelog) reports that selecting the deprecated RakNet transport now logs an error rather than a warning. Do not assume RakNet remains supported in newer versions.

## Manual verification (disposable instances)

1. Configure a disposable BDS instance with NetherNet. Automatic Playit resolution should show the transport warning rather than create or reuse a legacy tunnel. Existing server settings/tunnels should remain unchanged. Check Settings and dashboard for the warning/absence of an automatically advertised legacy address.
2. For a disposable BDS build known to support RakNet, explicitly configure RakNet and restart. Verify the legacy Playit tunnel resolves and join from a separate supported Minecraft client.
3. For a NetherNet-compatible external setup, follow Playit's guide and verify a remote client can join before using a manual custom address.
4. Verify PocketMine, Geyser configured for a supported legacy UDP transport, Java, and Simple Voice Chat continue through their existing workflows. No changes to their transport settings are implied.
5. Separately test direct LAN joining. A Terracotta loading error on direct LAN does not establish a Playit tunnel problem.

Automated tests exercise simulated HTTP only. Real account provisioning and remote gameplay are not verified by these tests.
