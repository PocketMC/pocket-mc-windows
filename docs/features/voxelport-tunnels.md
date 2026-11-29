# VoxelPort Tunnel Integration

[VoxelPort](https://voxelport.in) is an optional second way to give a server a public address, next to Playit.gg.
Playit.gg remains the default; nothing changes for servers that do not choose VoxelPort.

## What it does
- Java, Bedrock through Geyser, Simple Voice Chat and custom `name.voxelport.in` addresses.
- Relays in India, Europe and Los Angeles, chosen per server or automatically.
- A VoxelPort card on the Tunnel page and VoxelPort relays on the Network Status page.
- A server using VoxelPort needs no Playit agent and creates no Playit tunnels.

## What the user does
1. Press **Download VoxelPort**, then **Sign in with Discord**. Joining the VoxelPort Discord server is required.
2. Set a server's **Public Address** to VoxelPort in its settings, or tick **Use VoxelPort for new servers**.
3. Start the server. With Geyser, restart once after the first address so Geyser can advertise it.

Custom addresses and voice chat are VoxelPort supporter perks. They apply to one server per PC, the one with
**Use my VoxelPort perks on this server** turned on.

## Custom tunnels and logs
The Tunnel page can create up to 4 tunnels for any local port: Minecraft Java, Minecraft Bedrock, or Custom TCP, UDP or
both. Custom types are for any game and need a VoxelPort Supporter rank; the app enforces this, and refuses common
remote-access, file-sharing, mail and database ports. A tunnel can use `name.voxelport.in` (supporters) or show the DNS
record for the user's own domain. **Console Logs** shows what every VoxelPort tunnel reports, with player addresses hidden.
Custom TCP/UDP needs agent 1.0.1 or newer.

## The agent, and how it updates

PocketMC runs `voxelport-agent.exe` ([source](https://github.com/VOXELPORT/voxelport-agent)) from `tunnel\agent\<version>\`
and talks to it with one JSON object per line.

**This is code PocketMC downloads and updates without a PocketMC release**, so please weigh it:
- Releases are read from `https://cli.voxelport.in/agent/v1/stable.json` and installed only if signed (ECDSA P-256) with
  one of the two public keys in `VoxelPortRuntime`. The private keys are held by VoxelPort.
- Size and SHA-256 are checked, older versions are refused, and a version that does not answer correctly is discarded.
- Nothing is downloaded until a user asks for VoxelPort or starts a server set to it.
- The daily update check can be switched off on the VoxelPort card. A running tunnel is never interrupted.
- The program is not code-signed yet.

## Where the code is
- `PocketMC.Infrastructure/Tunnel/VoxelPort/`: running the agent, installing and updating it, relay status.
- `PocketMC.Desktop/Features/Tunnel/VoxelPort*`: the coordinator, card and update schedule.
- `InstanceTunnelOrchestrator` branches to VoxelPort before any Playit check.
