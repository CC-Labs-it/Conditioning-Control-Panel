# Mac test changes

## Package compatibility

`DiskImageTests.test_offline_controller_launch_uses_the_mounted_app_without_a_runtime_override` replaces the synthetic app stage with an empty directory and an empty expected-file set. Those fixtures contain no Mach-O bytes that a system tool could inspect. The controller now checks one additional call with that same app, manifest and report. It retains all previous launch, signing, digest and read-only mount checks. The new `DeploymentTests` exercise the real parser and the package probe inspects the restored signed files.
