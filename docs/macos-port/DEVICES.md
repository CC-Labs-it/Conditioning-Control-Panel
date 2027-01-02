# Mac device and pairing compatibility

**Source review only.** At `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad`, the Avalonia
head already selects shared .NET providers on Mac. This review used no hardware,
network sessions, phone, Discord client or privacy grants. Hardware support and
end-to-end pairing remain unverified.

## Haptics and Bluetooth

[Startup](../../CCP.Avalonia/App.axaml.cs#L1668-L1676) constructs the shared haptic
service. [Auto-connect](../../CCP.Core/Services/Haptics/HapticService.cs#L1220-L1236)
checks the saved preference and provider selection, then refuses a sandboxed run.
This guard covers startup. Manual Connect can still reach a device, so keep that
action out of automated checks.

* **Intiface and Buttplug.** The [managed client](../../CCP.Core/Services/Haptics/ButtplugProviderV2.cs#L14-L22)
  uses Buttplug 5.0.1 and message spec v4. Its [connection path](../../CCP.Core/Services/Haptics/ButtplugProviderV2.cs#L238-L273)
  normalizes the configured address and asks the server to scan. The default
  [address](../../CCP.Core/Services/Haptics/ButtplugUrl.cs#L7-L26) is loopback.
  The v3 fallback in [#6810](https://github.com/CC-Labs-it/Conditioning-Control-Panel/pull/6810)
  is absent from this revision. Compatibility with older servers remains open.
* **Lovense and LAN.** [The command provider](../../CCP.Core/Services/Haptics/LovenseProviderV2.cs#L951-L1005)
  starts with loopback when no address is set. A configured phone uses the existing
  Game Mode candidates. [Toy events](../../CCP.Core/Services/Haptics/LovenseToyEventsClient.cs#L141-L206)
  use a separate WebSocket, so command success alone cannot establish event support.
  Real LAN reachability, certificate handling and Mac network permission behavior
  remain unverified. Keep addresses and device identifiers out of published logs.
* **Bluetooth.** Intiface or the Lovense companion manages discovery and pairing.
  The CCP paths above operate on provider connections and expose no direct Mac
  Bluetooth scanner. There is no reason to add one for these existing paths.

## Discord and phone pairing

[Presence startup](../../CCP.Avalonia/App.axaml.cs#L490-L510) requires the saved
opt-in, a linked account and online mode. [The service](../../CCP.Core/Services/Account/DiscordRichPresenceService.cs#L90-L115)
also refuses sandboxed runs. DiscordRichPresence 1.6.1.70 owns IPC discovery.
The existing Linux test points a fake socket at a temporary runtime directory.
It cannot establish discovery of a real Mac Discord client.

[Remote Control](../../CCP.Avalonia/Views/Tabs/RemoteControlTabView.axaml.cs#L247-L264)
renders a QR image with QRCoder and Avalonia. The [pairing URL](../../CCP.Core/Services/RemoteControl/RemoteRelay.cs#L41-L52)
keeps the session code and PIN in its fragment. This uses the existing relay,
independent of Lovense LAN setup. Do not export the QR, URL, code or PIN.

## Existing isolated checks

These cases are available for the hosted Mac test run. None establishes a live connection.

* [HapticsCoreTests.AutoConnectSkipsAMockOnlySetup](../../Tests/CCP.Core.Tests/HapticsCoreTests.cs#L146-L158)
  covers the mock-only startup path.
* [DiscordRichPresenceTests.StartupSeedsCoreActivitiesWithoutEnablingTheRpc](../../Tests/CCP.Avalonia.Tests/DiscordRichPresenceTests.cs#L199-L227)
  leaves the RPC client disabled.
* [RemoteRelayTests.Start_pairs_with_a_pin_and_the_url_carries_it_in_the_fragment](../../Tests/CCP.Core.Tests/RemoteRelayTests.cs#L2120-L2134)
  uses a fake relay. [RemoteControlTabTests.Toggle_is_gated_waiver_is_honest_and_the_qr_draws](../../Tests/CCP.Avalonia.Tests/RemoteControlTabTests.cs#L26-L66)
  keeps the relay inactive and renders a fixture QR.
