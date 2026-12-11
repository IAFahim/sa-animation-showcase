# Showcase #18: two-bone Vulkan canary

**One thing must not break:** a successful pose readback must contain the requested sample, not an untouched output row. This checks the synthetic GPU pipeline; it cannot establish which licensed asset the ECS recorder selected or which request serial it consumed.

- Base: Showcase `517772e4ce10c4696a4c567003079bad7754ebe2`; package `com.sa.unity` `3e470718c8c527f4000d3835643bfc0a1b50100e`.
- [Canary source](https://github.com/IAFahim/sa-animation-showcase/blob/9fdbe27ad303720b930aaeeaa0c2e079ad2db7a6/.proof/showcase18/VulkanPoseFreshnessCanary.cs.txt), SHA-256 `327b74f3d80b5c17108c473fc4a76df4e18dea5ef6cd18f881e443a79a6eac15`.
- [Portable replay](https://github.com/IAFahim/sa-animation-showcase/blob/491e9db31e8eb5dc5fdb1539fb1cea2ec5a25ebe/.proof/showcase18/VulkanPoseFreshnessReplay.cs.txt), SHA-256 `0f687e03c92a4dbb2e5546c4deae93d91766c8e949fce5141e56e036f256f931`.
- The synthetic test fills both output rows before each dispatch, requests frames 1→3→1, and uses raw baked matrices as the independent expected values. The omitted dispatch must leave both sentinels intact. A wrong clip has the expected root and the wrong child; the wrong-root-mask case must match its own masked output, not merely differ from the full mask. The real graphics path is required, not an ignored test.

## Offline receipt

Compiled the exact canary plus the API doubles in Release with Roslyn / .NET SDK 10.0.404 and real NUnit assertions. **8/8 outcomes:** clean accepted; omitted B, stale B, wrong clip, wrong mask, missing child, non-finite child, and wrong graphics API rejected. Receipt SHA-256 `9909b73401e87d84a70619441788884e76ae4574cfe6c458f5564cd5ecb85c0e`. The doubles implement CPU matrices and an in-memory pose buffer; this does not compile against Unity assemblies or exercise Unity/Vulkan.

## Licensed synthetic run (not dispatched)

In the authorized disposable project, with the exact package pinned and its `SA.Tests` assembly discoverable, copy **only the canary** to the local package’s `Tests/Editor/VulkanPoseFreshnessCanary.cs` after checking its SHA-256. Do not copy the portable replay. Run a fresh isolated process (the pipeline writes shader global buffers):

```bash
"$UNITY" -batchmode -force-vulkan -projectPath "$PROJECT" -runTests \
  -testPlatform EditMode \
  -testFilter SA.Tests.VulkanPoseFreshnessCanary.PoisonedPoseRowsMustBeOverwrittenByTheRequestedSample \
  -testResults "$XML" -logFile "$LOG"
```

No `-nographics` and no `-quit`. Accept only a22, Vulkan, successful exit, and exactly one matching NUnit case executed and passed, with no failed/skipped/error. A missing test or nonmatching/missing receipt is inconclusive. No licensed clip assets are needed for this synthetic test. Keep XML/log local or share a non-sensitive receipt only.

After the canary, the licensed Flying Mage capture still needs a producer record tied to the same submitted request and actual shader sample addresses, plus selected entity index/version, clip/rig identity, effective per-bone contribution and slot generation. A queue record or a matching A2 matrix by itself does not encode request identity. Keep the established 1° and 1 cm verdict thresholds unchanged.
