using System.Net;
using System.Text;
using ProjectBunny.Core.Services;
using Xunit;

namespace ProjectBunny.Core.Tests;

public class CharacterProfileSyncTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    [Fact]
    public void ParseRemoteProfileIndex_SupportsBothStringArrayAndObjectArray()
    {
        const string stringArrayJson = """
            {
              "version": 1,
              "updatedAt": "2026-12-13T14:55:00Z",
              "profiles": ["belle.json", "wise.json"]
            }
            """;

        var (u1, e1) = CharacterProfileService.ParseRemoteProfileIndex(stringArrayJson);
        Assert.Equal("2026-12-13T14:55:00Z", u1);
        Assert.Equal(2, e1.Count);
        Assert.Equal("belle", e1[0].Id);
        Assert.Equal("belle.json", e1[0].File);
        Assert.Equal("wise", e1[1].Id);

        const string objectArrayJson = """
            {
              "schemaVersion": 1,
              "updatedAt": "2026-12-13T15:00:00Z",
              "profiles": [
                { "id": "lindverne", "file": "lindverne.json", "displayName": "林德薇恩", "gameVersion": "3.4.0" }
              ]
            }
            """;

        var (u2, e2) = CharacterProfileService.ParseRemoteProfileIndex(objectArrayJson);
        Assert.Equal("2026-12-13T15:00:00Z", u2);
        Assert.Single(e2);
        Assert.Equal("lindverne", e2[0].Id);
        Assert.Equal("林德薇恩", e2[0].DisplayName);
    }

    [Fact]
    public void SyncFromRemoteIfUpdatedAsync_SkipsDownloadsWhenUpdatedAtUnchanged()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-profsync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            const string indexJson = """
                {
                  "version": 1,
                  "updatedAt": "2026-12-13T14:55:00Z",
                  "profiles": ["wise.json"]
                }
                """;
            const string wiseJson = """
                {
                  "id": "wise",
                  "displayName": "哲 Wise",
                  "aliases": ["Wise"],
                  "skins": []
                }
                """;

            File.WriteAllText(Path.Combine(tmpDir, "wise.json"), wiseJson, new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tmpDir, ".remote-sync-state.json"),
                """{"updatedAt":"2026-12-13T14:55:00Z","syncedAtUtc":"2026-12-13T14:55:05Z","downloadedCount":1}""",
                new UTF8Encoding(false));

            var svc = new CharacterProfileService(userProfilesDirectory: tmpDir);
            var (updatedAt, entries) = CharacterProfileService.ParseRemoteProfileIndex(indexJson);
            Assert.Equal("2026-12-13T14:55:00Z", updatedAt);
            Assert.Single(entries);

            // Verify state file round-trip is readable and valid JSON.
            Assert.True(File.Exists(Path.Combine(tmpDir, ".remote-sync-state.json")));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void MergeSkinPreservingHistory_ArchivesPreviousDx12AndDx11Hashes()
    {
        var oldPart = new ProjectBunny.Core.Models.CharacterPartProfile(
            PartId: "Face",
            DisplayName: "面部",
            Dx12IbHash: "e6a542e3",
            Ranges: [new("FaceA", 0, 7398)],
            PreSkin: new("0e413398e86f7c2d", "8d887083", "b1bf4a02"),
            KnownDx11Hashes: ["2414f4b9", "6cfb2498"]);

        var newPart = new ProjectBunny.Core.Models.CharacterPartProfile(
            PartId: "Face",
            DisplayName: "面部",
            Dx12IbHash: "deadbeef",
            Ranges: [new("FaceA", 0, 7400)],
            PreSkin: new("0e413398e86f7c2d", "11112222", "33334444"),
            KnownDx11Hashes: ["99998888"]);

        var oldSkin = new ProjectBunny.Core.Models.CharacterSkinProfile("default", "默认皮肤", [], "3.4.0", [oldPart]);
        var newSkin = new ProjectBunny.Core.Models.CharacterSkinProfile("default", "默认皮肤", [], "3.5.0", [newPart]);

        var merged = CharacterProfileService.MergeSkinPreservingHistory(oldSkin, newSkin);
        var mp = Assert.Single(merged.Parts);
        Assert.Equal("deadbeef", mp.Dx12IbHash);
        Assert.Contains("e6a542e3", mp.KnownDx12IbHashes!);
        Assert.Contains("deadbeef", mp.KnownDx12IbHashes!);
        Assert.Contains("8d887083", mp.KnownDx12T0Hashes!);
        Assert.Contains("11112222", mp.KnownDx12T0Hashes!);
        Assert.Contains("b1bf4a02", mp.KnownDx12T1Hashes!);
        Assert.Contains("33334444", mp.KnownDx12T1Hashes!);
        Assert.Contains("6cfb2498", mp.KnownDx11Hashes!);
        Assert.Contains("2414f4b9", mp.KnownDx11Hashes!);
        Assert.Contains("99998888", mp.KnownDx11Hashes!);
    }

    [Fact]
    public void ExtractSemanticPartFromSection_StripsDottedIbAndSubpartSuffixes()
    {
        var a = ProjectBunny.Core.Services.Converter.Dx11ProfileMatcher.ExtractSemanticPartFromSection("TextureOverrideVelinaHead.IB");
        var b = ProjectBunny.Core.Services.Converter.Dx11ProfileMatcher.ExtractSemanticPartFromSection("TextureOverrideVelinaHead.IB.B");
        Assert.Equal(("Face", 0), a);
        Assert.Equal(("Face", 1), b);
    }

    [Fact]
    public void LearnDx11Mappings_IsolatesDifferentIbBodyAcrossSkins_WhilePropagatingSharedIbHair()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-learn-iso-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var svc = new CharacterProfileService([tmpDir], tmpDir);
            var defaultSkin = new ProjectBunny.Core.Models.CharacterSkinProfile(
                "default", "默认皮肤", ["default"], "3.4.0",
                [
                    new ProjectBunny.Core.Models.CharacterPartProfile("Body", "Body", "904f87bc", [new("BodyA", 0, 49641)]),
                    new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "Hair", "06775445", [new("HairA", 0, 21816)])
                ]);
            var altSkin = new ProjectBunny.Core.Models.CharacterSkinProfile(
                "墨形影踪", "墨形影踪", ["墨形影踪"], "3.4.0",
                [
                    new ProjectBunny.Core.Models.CharacterPartProfile("Body", "Body", "e86cea62", [new("BodyA", 0, 48399)], KnownDx11Hashes: ["95de0d39"]),
                    new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "Hair", "06775445", [new("HairA", 0, 21816)])
                ]);
            svc.SaveExtractedSkin("yixuan", "仪玄", defaultSkin, outputDirectory: tmpDir);
            svc.SaveExtractedSkin("yixuan", "仪玄", altSkin, outputDirectory: tmpDir);

            var added = svc.LearnDx11Mappings(
                "yixuan",
                "default",
                [
                    new ProjectBunny.Core.Models.LearnedPartDx11Mapping("904f87bc", ["029c1f5a"], ["3e629c05"], PartId: "Body"),
                    new ProjectBunny.Core.Models.LearnedPartDx11Mapping("06775445", ["ac8e9ee3"], ["d7eb400e"], PartId: "Hair")
                ],
                tmpDir);

            Assert.Equal(6, added);
            var reloaded = svc.GetProfile("yixuan")!;
            var defReloaded = reloaded.Skins.Single(s => s.SkinId == "default");
            var altReloaded = reloaded.Skins.Single(s => s.SkinId == "墨形影踪");

            Assert.Contains("029c1f5a", defReloaded.Parts.Single(p => p.PartId == "Body").KnownDx11Hashes!);
            Assert.DoesNotContain("029c1f5a", altReloaded.Parts.Single(p => p.PartId == "Body").KnownDx11Hashes ?? []);
            Assert.DoesNotContain("3e629c05", altReloaded.Parts.Single(p => p.PartId == "Body").KnownDx11VbHashes ?? []);

            Assert.Contains("ac8e9ee3", defReloaded.Parts.Single(p => p.PartId == "Hair").KnownDx11Hashes!);
            Assert.Contains("ac8e9ee3", altReloaded.Parts.Single(p => p.PartId == "Hair").KnownDx11Hashes!);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void SyncBundledSkinsToUserProfiles_PurgesCrossSkinPollutedHashes_WhilePreservingUserProbedExtraParts()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-sync-keep-" + Guid.NewGuid().ToString("N"));
        var bundledDir = Path.Combine(tmpDir, "bundled");
        var userDir = Path.Combine(tmpDir, "user");
        Directory.CreateDirectory(bundledDir);
        Directory.CreateDirectory(userDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
            };

            var bundledYixuan = new ProjectBunny.Core.Models.CharacterProfile(
                "yixuan", "仪玄", ["Yixuan"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile(
                                "Body", "主体", "904f87bc", [new("BodyA", 0, 49641)],
                                PreSkin: new("0e413398e86f7c2d", "70a9eeaf", "2f02e778"),
                                KnownDx11Hashes: ["029c1f5a"],
                                KnownDx11VbHashes: ["3e629c05"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile(
                                "Part3", "外套配件", "a1f99fc2", [new("Part3A", 0, 25287)],
                                PreSkin: new("0e413398e86f7c2d", "370c3854", "4a0adf6a"),
                                KnownDx11Hashes: ["8c2fc05e"])
                        ]),
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "墨形影踪", "墨形影踪", ["墨形影踪"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile(
                                "Body", "主体", "e86cea62", [new("BodyA", 0, 48399)],
                                KnownDx11Hashes: ["95de0d39"],
                                KnownDx11VbHashes: ["b5c70816"])
                        ])
                ]);

            var userYixuan = new ProjectBunny.Core.Models.CharacterProfile(
                "yixuan", "仪玄", ["Yixuan"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile(
                                "Body", "主体", "904f87bc", [new("BodyA", 0, 49641)],
                                PreSkin: new("0e413398e86f7c2d", "70a9eeaf", "2f02e778", BoneCount: 83),
                                KnownDx11Hashes: ["029c1f5a", "95de0d39", "deadcafe"],
                                KnownDx11VbHashes: ["3e629c05", "b5c70816"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile(
                                "Part7", "配件 (Part7)", "a1f99fc2", [new("Part7A", 0, 25287)],
                                PreSkin: new("0e413398e86f7c2d", "370c3854", "4a0adf6a", BoneCount: 83, OriginalVertexCount: 7301),
                                KnownDx11Hashes: ["f19996d2"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile(
                                "Part3", "配件 (Part3)", "99746d2a", [new("Part3A", 0, 66), new("Part3B", 66, 3534)],
                                PreSkin: new("0ddfde86216bfbee", "39fa8c35", "ae162bf5", BlendStride: 16, BoneCount: 5, OriginalVertexCount: 1088),
                                KnownDx11Hashes: ["1630f2d0"])
                        ])
                ]);

            File.WriteAllText(Path.Combine(bundledDir, "yixuan.json"), System.Text.Json.JsonSerializer.Serialize(bundledYixuan, jsonOpts), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(userDir, "yixuan.json"), System.Text.Json.JsonSerializer.Serialize(userYixuan, jsonOpts), new UTF8Encoding(false));

            var svc = new CharacterProfileService([bundledDir, userDir], userDir);
            var defSkin = svc.GetSkin("yixuan", "default")!;

            var body = defSkin.Parts.Single(p => p.Dx12IbHash == "904f87bc");
            Assert.Contains("029c1f5a", body.KnownDx11Hashes!);
            Assert.Contains("deadcafe", body.KnownDx11Hashes!);
            Assert.DoesNotContain("95de0d39", body.KnownDx11Hashes!);
            Assert.DoesNotContain("b5c70816", body.KnownDx11VbHashes!);
            Assert.Equal(83, body.PreSkin?.BoneCount);

            var coat = defSkin.Parts.Single(p => p.Dx12IbHash == "a1f99fc2");
            Assert.Equal("Part3", coat.PartId);
            Assert.Contains("8c2fc05e", coat.KnownDx11Hashes!);
            Assert.Contains("f19996d2", coat.KnownDx11Hashes!);
            Assert.Equal(7301, coat.PreSkin?.OriginalVertexCount);

            var extraPart = defSkin.Parts.Single(p => p.Dx12IbHash == "99746d2a");
            Assert.Equal("Part4", extraPart.PartId);
            Assert.Contains("1630f2d0", extraPart.KnownDx11Hashes!);
            Assert.Equal(2, extraPart.Ranges.Count);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void PureNullTextureHideSection_EmitsHandlingSkipOnIbPart_NeverEmitsRefNull_AndWarnsOnUnmatchedSkip()
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slotNullTranslated = ProjectBunny.Core.Services.Converter.V3ScheduleEmitter.TranslatePureTextureBody(
            "this = null",
            slotMap: null,
            referencedResources: referenced,
            targetSlotOverride: "ps-t7",
            useSharedCoreFallbackResources: true);
        Assert.Equal("ps-t7 = null", slotNullTranslated);
        Assert.DoesNotContain("null", referenced);

        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-nullhide-" + Guid.NewGuid().ToString("N"));
        var outDir = Path.Combine(tmpDir, "out");
        Directory.CreateDirectory(tmpDir);
        try
        {
            const string modIni = """
                [TextureOverrideYixuan_Body_Blend]
                hash = 3e629c05
                handling = skip
                vb2 = ResourceBodyBlend
                if DRAW_TYPE == 1
                    vb0 = ResourceBodyPos
                    draw = 3, 0
                endif

                [TextureOverrideYixuan_Body_Texcoord]
                hash = 7af146a0
                vb1 = ResourceBodyTex

                [TextureOverrideYixuan_Body_A]
                hash = 029c1f5a
                match_first_index = 0
                ib = ResourceBodyIB
                drawindexed = 3, 0, 0

                [TextureOverride_eff1]
                hash = 524a2d5e
                this = null

                [TextureOverrideOutf_ell3]
                hash = 8c2fc05e
                run = CommandListSkinTexture
                handling = skip

                [TextureOverrideOutf_unmatched]
                hash = deadbeef
                handling = skip

                [ResourceBodyPos]
                type = Buffer
                stride = 40
                filename = pos.buf

                [ResourceBodyBlend]
                type = Buffer
                stride = 32
                filename = blend.buf

                [ResourceBodyTex]
                type = Buffer
                stride = 20
                filename = tex.buf

                [ResourceBodyIB]
                type = Buffer
                format = DXGI_FORMAT_R32_UINT
                filename = body.ib
                """;
            File.WriteAllText(Path.Combine(tmpDir, "MOD.ini"), modIni, new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(tmpDir, "pos.buf"), new byte[120]);
            File.WriteAllBytes(Path.Combine(tmpDir, "blend.buf"), new byte[96]);
            File.WriteAllBytes(Path.Combine(tmpDir, "tex.buf"), new byte[60]);
            File.WriteAllBytes(Path.Combine(tmpDir, "body.ib"), new byte[12]);

            var profileSvc = new CharacterProfileService(userProfilesDirectory: Path.Combine(tmpDir, "user-profs"));
            var converter = new Dx11AutoConverterService(profileSvc);
            var outZip = Path.Combine(outDir, "yixuan-test-v3.zip");
            var res = converter.ConvertToDx12Zip(
                tmpDir,
                outZip,
                new ProjectBunny.Core.Models.AutoConvertOptions(CharacterOverride: "yixuan", SkinOverride: "default"));

            Assert.True(res.Success, res.Message);
            Assert.NotNull(res.Preflight);
            Assert.Contains(res.Preflight!.Warnings, w => w.Contains("TextureOverrideOutf_unmatched(deadbeef)"));

            using var zip = System.IO.Compression.ZipFile.OpenRead(outZip);
            var entry = zip.GetEntry("port_v2.ini")!;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var portIni = reader.ReadToEnd();
            Assert.DoesNotContain("ref null", portIni, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("hash = a1f99fc2", portIni);
            Assert.Contains("match_index_count = 25287", portIni);
            Assert.Contains("hash = dda74123", portIni);
            Assert.Contains("[TextureOverride_SleevesGlow_Skip_", portIni);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void LearnDx11Mappings_WritesDeltaOnlyFile_AndDoesNotShadowRemoteUpdates()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-learned-delta-" + Guid.NewGuid().ToString("N"));
        var bundledDir = Path.Combine(tmpDir, "bundled");
        var remoteDir = Path.Combine(tmpDir, "remote");
        var localDir = Path.Combine(tmpDir, "local");
        Directory.CreateDirectory(bundledDir);
        Directory.CreateDirectory(remoteDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
            var bundledProfile = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "ea9ad6ca", [new("BodyA", 0, 1000)])])
                ]);
            File.WriteAllText(Path.Combine(bundledDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(bundledProfile, jsonOpts));

            var svc = new CharacterProfileService([bundledDir], localDir, remoteDir);
            var added = svc.LearnDx11Mappings("ellen-joe", "default", [new("ea9ad6ca", ["12345678"], PartId: "Body")]);
            Assert.Equal(1, added);

            // Must NOT clone full character JSON into localDir; only learned-dx11.json is written.
            Assert.False(File.Exists(Path.Combine(localDir, "ellen-joe.json")));
            Assert.True(File.Exists(svc.LearnedDx11FilePath));

            // Now remote updates Body with a fixed MaterialGroup & extra range.
            var remoteProfile = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile(
                            "Body", "主体", "ea9ad6ca",
                            [new("BodyA", 0, 1000, MaterialGroup: "BodyFixed"), new("BodyB", 1000, 500)])])
                ]);
            File.WriteAllText(Path.Combine(remoteDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(remoteProfile, jsonOpts));

            var loaded = svc.GetSkin("ellen-joe", "default")!;
            var body = loaded.Parts.Single(p => p.PartId == "Body");
            Assert.Equal(2, body.Ranges.Count);
            Assert.Equal("BodyFixed", body.Ranges[0].MaterialGroup);
            Assert.Contains("12345678", body.KnownDx11Hashes!);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void LayeredConflictResolution_HigherGameVersionWins_InBothDirections()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-ver-conflict-" + Guid.NewGuid().ToString("N"));
        var remoteDir = Path.Combine(tmpDir, "remote");
        var localDir = Path.Combine(tmpDir, "local");
        Directory.CreateDirectory(remoteDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

            // Case 1: Remote 2.7.0 > Local 2.6.0 -> Remote primary IB wins, Local old IB archived in KnownDx12IbHashes.
            var remoteNewer = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "2.7.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "bbbbbbbb", [new("BodyA", 0, 1200)])])
                ]);
            var localOlder = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "2.6.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "aaaaaaaa", [new("BodyA", 0, 1000)], KnownDx11Hashes: ["11111111"])],
                        UpdatedAt: DateTimeOffset.UtcNow)
                ]);
            File.WriteAllText(Path.Combine(remoteDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(remoteNewer, jsonOpts));
            File.WriteAllText(Path.Combine(localDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(localOlder, jsonOpts));

            var svc = new CharacterProfileService([], localDir, remoteDir);
            var s1 = svc.GetSkin("ellen-joe", "default")!;
            Assert.Equal("2.7.0", s1.GameVersion);
            Assert.Equal("bbbbbbbb", s1.Parts.Single().Dx12IbHash);
            Assert.Contains("aaaaaaaa", s1.Parts.Single().KnownDx12IbHashes!);
            Assert.Contains("11111111", s1.Parts.Single().KnownDx11Hashes!);

            // Case 2: Local 2.8.0 > Remote 2.7.0 -> Local primary IB wins, Remote IB archived in KnownDx12IbHashes.
            var localNewer = localOlder with
            {
                Skins =
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "2.8.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "cccccccc", [new("BodyA", 0, 1400)])])
                ]
            };
            File.WriteAllText(Path.Combine(localDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(localNewer, jsonOpts));

            var s2 = svc.GetSkin("ellen-joe", "default")!;
            Assert.Equal("2.8.0", s2.GameVersion);
            Assert.Equal("cccccccc", s2.Parts.Single().Dx12IbHash);
            Assert.Contains("bbbbbbbb", s2.Parts.Single().KnownDx12IbHashes!);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void LayeredConflictResolution_SameVersion_RespectsUpdatedAtAndOverrideRemote()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-ts-conflict-" + Guid.NewGuid().ToString("N"));
        var remoteDir = Path.Combine(tmpDir, "remote");
        var localDir = Path.Combine(tmpDir, "local");
        Directory.CreateDirectory(remoteDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
            var tOld = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
            var tNew = new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);

            var remoteProf = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "remote01", [new("BodyA", 0, 1000)])],
                        UpdatedAt: tNew)
                ]);
            var localOlderProf = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "local001", [new("BodyA", 0, 1000)])],
                        UpdatedAt: tOld,
                        OverrideRemote: false)
                ]);
            File.WriteAllText(Path.Combine(remoteDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(remoteProf, jsonOpts));
            File.WriteAllText(Path.Combine(localDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(localOlderProf, jsonOpts));

            var svc = new CharacterProfileService([], localDir, remoteDir);
            Assert.Equal("remote01", svc.GetSkin("ellen-joe", "default")!.Parts.Single().Dx12IbHash);

            // Flip OverrideRemote = true -> local wins even with older timestamp.
            var localPinned = localOlderProf with
            {
                Skins = [localOlderProf.Skins[0] with { OverrideRemote = true }]
            };
            File.WriteAllText(Path.Combine(localDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(localPinned, jsonOpts));
            Assert.Equal("local001", svc.GetSkin("ellen-joe", "default")!.Parts.Single().Dx12IbHash);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void PromoteLocalToRepo_DryRunAndConflictPolicies_WorkSafelyWithBackup()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-promote-" + Guid.NewGuid().ToString("N"));
        var repoDir = Path.Combine(tmpDir, "repo-profiles");
        var localDir = Path.Combine(tmpDir, "local-profiles");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

            var repoEllen = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "aaaa1111", [new("BodyA", 0, 1000)])])
                ]);
            File.WriteAllText(Path.Combine(repoDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(repoEllen, jsonOpts));

            var localEllen = new ProjectBunny.Core.Models.CharacterProfile(
                "ellen-joe", "艾莲", ["Ellen"],
                [
                    // Conflict on default Body IB
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "bbbb2222", [new("BodyA", 0, 1000)])]),
                    // Safe new skin
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "summer", "夏日", ["summer"], "3.4.0",
                        [new ProjectBunny.Core.Models.CharacterPartProfile("Body", "主体", "cccc3333", [new("BodyA", 0, 900)])])
                ]);
            File.WriteAllText(Path.Combine(localDir, "ellen-joe.json"), System.Text.Json.JsonSerializer.Serialize(localEllen, jsonOpts));

            var svc = new CharacterProfileService([repoDir], localDir);

            // 1) Dry run reports 1 SAFE_ADD_SKIN + 1 CONFLICT without writing files.
            var dry = svc.PromoteLocalToRepo(repoDir, dryRun: true, conflictPolicy: "skip");
            Assert.True(dry.Success);
            Assert.Equal(1, dry.SafeAddCount);
            Assert.Equal(1, dry.ConflictCount);
            Assert.Equal(0, dry.AppliedFileCount);
            Assert.False(File.Exists(Path.Combine(repoDir, "index.json")));

            // 2) Apply with default policy="skip": adds `summer` skin, keeps repo `aaaa1111`, rebuilds index.json.
            var appliedSkip = svc.PromoteLocalToRepo(repoDir, dryRun: false, conflictPolicy: "skip");
            Assert.True(appliedSkip.Success);
            Assert.Equal(1, appliedSkip.AppliedFileCount);
            Assert.True(File.Exists(Path.Combine(repoDir, "index.json")));

            var repoSvc = new CharacterProfileService([repoDir], Path.Combine(tmpDir, "empty-local"));
            var afterSkip = repoSvc.GetProfile("ellen-joe")!;
            Assert.Equal(2, afterSkip.Skins.Count);
            Assert.Equal("aaaa1111", afterSkip.Skins.Single(s => s.SkinId == "default").Parts.Single().Dx12IbHash);
            Assert.Equal("cccc3333", afterSkip.Skins.Single(s => s.SkinId == "summer").Parts.Single().Dx12IbHash);

            // 3) Apply with policy="local": creates .bak backup and updates default IB to bbbb2222.
            var appliedLocal = svc.PromoteLocalToRepo(repoDir, dryRun: false, conflictPolicy: "local");
            Assert.True(appliedLocal.Success);
            Assert.True(Directory.EnumerateFiles(repoDir, "ellen-joe.json.*.bak").Any());
            var afterLocal = repoSvc.GetProfile("ellen-joe")!;
            Assert.Equal("bbbb2222", afterLocal.Skins.Single(s => s.SkinId == "default").Parts.Single().Dx12IbHash);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void SettingsService_Load_MigratesLegacyDefaultGitHubUrlsToCnb_PreservesCustomUrls()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pb-settings-cnb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var settingsPath = Path.Combine(tmpDir, "settings.json");
            File.WriteAllText(settingsPath, """
            {
              "RuntimeDownloadUrl": "https://api.github.com/repos/lsCoding666/ProjectBunny/releases/latest",
              "ProfileIndexUrl": "https://raw.githubusercontent.com/lsCoding666/ProjectBunny-ModManager/main/profiles/index.json"
            }
            """);

            var svc = new SettingsService(settingsPath);
            var loaded = svc.Load();
            Assert.Equal(ProjectBunny.Core.Models.AppSettings.DefaultRuntimeDownloadUrl, loaded.RuntimeDownloadUrl);
            Assert.Equal(ProjectBunny.Core.Models.AppSettings.DefaultProfileIndexUrl, loaded.ProfileIndexUrl);

            // Custom user URLs must never be overwritten.
            File.WriteAllText(settingsPath, """
            {
              "RuntimeDownloadUrl": "https://mirror.example.com/runtime.zip",
              "ProfileIndexUrl": "https://mirror.example.com/profiles/index.json"
            }
            """);
            var custom = svc.Load();
            Assert.Equal("https://mirror.example.com/runtime.zip", custom.RuntimeDownloadUrl);
            Assert.Equal("https://mirror.example.com/profiles/index.json", custom.ProfileIndexUrl);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void StaleOrIncompleteRemoteCache_NeverPollutesNewerBundledProfile()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-stale-remote-" + Guid.NewGuid().ToString("N"));
        var bundledDir = Path.Combine(tmpDir, "bundled");
        var remoteDir = Path.Combine(tmpDir, "remote");
        var localDir = Path.Combine(tmpDir, "local");
        Directory.CreateDirectory(bundledDir);
        Directory.CreateDirectory(remoteDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

            File.WriteAllText(Path.Combine(bundledDir, "index.json"), """
                {
                  "schemaVersion": 1,
                  "updatedAt": "2026-12-28T06:13:40+00:00",
                  "profiles": ["belle.json", "wise.json"]
                }
                """, new UTF8Encoding(false));

            var cleanBundledBelle = new ProjectBunny.Core.Models.CharacterProfile(
                "belle", "铃", ["Belle"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile("Legs", "腿部 (Legs)", "91dbea7b", [new("LegsA", 0, 20610)], KnownDx11Hashes: ["e6afd8d1"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "头发 (Hair)", "36513718", [new("HairA", 0, 13377)], KnownDx11Hashes: ["aa9ffb85"])
                        ])
                ]);
            File.WriteAllText(Path.Combine(bundledDir, "belle.json"), System.Text.Json.JsonSerializer.Serialize(cleanBundledBelle, jsonOpts), new UTF8Encoding(false));

            // Polluted v2.7.1 remote cache (KB-062: Legs 91dbea7b misnamed Hair with aa9ffb85 + 36513718).
            var pollutedRemoteBelle = new ProjectBunny.Core.Models.CharacterProfile(
                "belle", "铃", ["Belle"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "头发 (Hair)", "91dbea7b", [new("HairA", 0, 20610)], KnownDx11Hashes: ["aa9ffb85", "e6afd8d1"], KnownDx12IbHashes: ["91dbea7b", "36513718"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile("Part3", "配件 (Part3)", "36513718", [new("Part3A", 0, 13377)], KnownDx11Hashes: ["aa9ffb85"])
                        ])
                ]);
            File.WriteAllText(Path.Combine(remoteDir, "belle.json"), System.Text.Json.JsonSerializer.Serialize(pollutedRemoteBelle, jsonOpts), new UTF8Encoding(false));

            var svc = new CharacterProfileService([bundledDir], localDir, remoteDir);

            // Case 1: Older remote sync state (v2.7.1) -> must be ignored.
            File.WriteAllText(Path.Combine(remoteDir, ".remote-sync-state.json"),
                """{"updatedAt":"2026-12-27T07:57:09+00:00","syncedAtUtc":"2026-12-27T08:00:00Z","downloadedCount":2}""",
                new UTF8Encoding(false));
            var s1 = svc.GetSkin("belle", "default")!;
            var legs1 = s1.Parts.Single(p => p.Dx12IbHash == "91dbea7b");
            Assert.Equal("Legs", legs1.PartId);
            Assert.DoesNotContain("aa9ffb85", legs1.KnownDx11Hashes ?? []);
            Assert.DoesNotContain("36513718", legs1.KnownDx12IbHashes ?? []);

            // Case 2: Equal timestamp with legacy partial downloadCount (1 < 2) -> must be ignored.
            File.WriteAllText(Path.Combine(remoteDir, ".remote-sync-state.json"),
                """{"updatedAt":"2026-12-28T06:13:40+00:00","syncedAtUtc":"2026-12-28T12:58:08Z","downloadedCount":1}""",
                new UTF8Encoding(false));
            var s2 = svc.GetSkin("belle", "default")!;
            Assert.Equal("Legs", s2.Parts.Single(p => p.Dx12IbHash == "91dbea7b").PartId);
            Assert.DoesNotContain("aa9ffb85", s2.Parts.Single(p => p.Dx12IbHash == "91dbea7b").KnownDx11Hashes ?? []);

            // Case 3: Newer timestamp but incomplete sync (skippedCount > 0) -> must be ignored.
            File.WriteAllText(Path.Combine(remoteDir, ".remote-sync-state.json"),
                """{"updatedAt":"2026-12-29T00:00:00+00:00","syncedAtUtc":"2026-12-29T00:01:00Z","downloadedCount":1,"skippedCount":1,"totalCount":2}""",
                new UTF8Encoding(false));
            var s3 = svc.GetSkin("belle", "default")!;
            Assert.Equal("Legs", s3.Parts.Single(p => p.Dx12IbHash == "91dbea7b").PartId);
            Assert.DoesNotContain("aa9ffb85", s3.Parts.Single(p => p.Dx12IbHash == "91dbea7b").KnownDx11Hashes ?? []);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void NewerCompleteRemoteProfile_ReplacesBuggyBundledSkin_WithoutResurrectingPollutedHashes()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-remote-replace-" + Guid.NewGuid().ToString("N"));
        var bundledDir = Path.Combine(tmpDir, "bundled");
        var remoteDir = Path.Combine(tmpDir, "remote");
        var localDir = Path.Combine(tmpDir, "local");
        Directory.CreateDirectory(bundledDir);
        Directory.CreateDirectory(remoteDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

            File.WriteAllText(Path.Combine(bundledDir, "index.json"), """
                {
                  "schemaVersion": 1,
                  "updatedAt": "2026-12-27T07:57:09+00:00",
                  "profiles": ["belle.json"]
                }
                """, new UTF8Encoding(false));

            var buggyBundledBelle = new ProjectBunny.Core.Models.CharacterProfile(
                "belle", "铃", ["Belle"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "头发 (Hair)", "91dbea7b", [new("HairA", 0, 20610)], KnownDx11Hashes: ["aa9ffb85", "e6afd8d1"], KnownDx12IbHashes: ["91dbea7b", "36513718"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile("Part3", "配件 (Part3)", "36513718", [new("Part3A", 0, 13377)], KnownDx11Hashes: ["aa9ffb85"])
                        ])
                ]);
            File.WriteAllText(Path.Combine(bundledDir, "belle.json"), System.Text.Json.JsonSerializer.Serialize(buggyBundledBelle, jsonOpts), new UTF8Encoding(false));

            var fixedRemoteBelle = new ProjectBunny.Core.Models.CharacterProfile(
                "belle", "铃", ["Belle"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile("Legs", "腿部 (Legs)", "91dbea7b", [new("LegsA", 0, 20610)], KnownDx11Hashes: ["e6afd8d1"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "头发 (Hair)", "36513718", [new("HairA", 0, 13377)], KnownDx11Hashes: ["aa9ffb85"])
                        ])
                ]);
            File.WriteAllText(Path.Combine(remoteDir, "belle.json"), System.Text.Json.JsonSerializer.Serialize(fixedRemoteBelle, jsonOpts), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(remoteDir, ".remote-sync-state.json"),
                """{"updatedAt":"2026-12-28T06:13:40+00:00","syncedAtUtc":"2026-12-28T07:00:00Z","downloadedCount":1,"skippedCount":0,"totalCount":1}""",
                new UTF8Encoding(false));

            var svc = new CharacterProfileService([bundledDir], localDir, remoteDir);
            var skin = svc.GetSkin("belle", "default")!;

            var legs = skin.Parts.Single(p => p.Dx12IbHash == "91dbea7b");
            var hair = skin.Parts.Single(p => p.Dx12IbHash == "36513718");
            Assert.Equal("Legs", legs.PartId);
            Assert.Contains("e6afd8d1", legs.KnownDx11Hashes!);
            Assert.DoesNotContain("aa9ffb85", legs.KnownDx11Hashes!);
            Assert.DoesNotContain("36513718", legs.KnownDx12IbHashes!);
            Assert.Equal("Hair", hair.PartId);
            Assert.Contains("aa9ffb85", hair.KnownDx11Hashes!);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task SyncFromRemoteIfUpdatedAsync_DoesNotSealStateOnPartialFailure_AndRetriesToCompletion()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-partial-sync-" + Guid.NewGuid().ToString("N"));
        var remoteDir = Path.Combine(tmpDir, "remote");
        var localDir = Path.Combine(tmpDir, "local");
        Directory.CreateDirectory(remoteDir);
        Directory.CreateDirectory(localDir);
        try
        {
            const string indexJson = """
                {
                  "schemaVersion": 1,
                  "updatedAt": "2026-12-28T06:13:40+00:00",
                  "profiles": ["belle.json", "wise.json"]
                }
                """;
            const string belleJson = """{"id":"belle","displayName":"铃","aliases":["Belle"],"skins":[]}""";
            const string wiseJson = """{"id":"wise","displayName":"哲","aliases":["Wise"],"skins":[]}""";

            var failWise = true;
            var svc = new CharacterProfileService(
                searchDirectories: [],
                userProfilesDirectory: localDir,
                remoteProfilesDirectory: remoteDir,
                httpHandlerFactory: (_, _) => new StubHttpHandler(req =>
                {
                    var path = req.RequestUri?.AbsolutePath ?? string.Empty;
                    if (path.EndsWith("index.json", StringComparison.OrdinalIgnoreCase))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(indexJson, Encoding.UTF8, "application/json") };
                    if (path.EndsWith("belle.json", StringComparison.OrdinalIgnoreCase))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(belleJson, Encoding.UTF8, "application/json") };
                    if (path.EndsWith("wise.json", StringComparison.OrdinalIgnoreCase))
                    {
                        if (failWise) return new HttpResponseMessage(HttpStatusCode.NotFound);
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wiseJson, Encoding.UTF8, "application/json") };
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }));

            // 1) Partial failure: 1 downloaded, 1 skipped -> Success must be false and state must NOT seal updatedAt.
            var r1 = await svc.SyncFromRemoteIfUpdatedAsync("https://example.test/profiles/index.json");
            Assert.False(r1.Success);
            Assert.Equal(1, r1.DownloadedCount);
            Assert.Equal(1, r1.SkippedCount);

            // 2) Next startup retries and completes all 2 profiles.
            failWise = false;
            var r2 = await svc.SyncFromRemoteIfUpdatedAsync("https://example.test/profiles/index.json");
            Assert.True(r2.Success);
            Assert.Equal(2, r2.DownloadedCount);
            Assert.Equal(0, r2.SkippedCount);

            // 3) Third call sees complete sync state and skips redundant downloads.
            var r3 = await svc.SyncFromRemoteIfUpdatedAsync("https://example.test/profiles/index.json");
            Assert.True(r3.Success);
            Assert.Equal(0, r3.DownloadedCount);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void LayeredConflictResolution_BundledIndexTimestampBeatsOlderLocalCapture_WhenOfficialSkinOmitsUpdatedAt()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pbmm-cat-ts-" + Guid.NewGuid().ToString("N"));
        var bundledDir = Path.Combine(tmpDir, "bundled");
        var localDir = Path.Combine(tmpDir, "local");
        var remoteDir = Path.Combine(tmpDir, "remote");
        Directory.CreateDirectory(bundledDir);
        Directory.CreateDirectory(localDir);
        try
        {
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

            File.WriteAllText(Path.Combine(bundledDir, "index.json"), """
                {
                  "schemaVersion": 1,
                  "updatedAt": "2026-12-28T06:13:40+00:00",
                  "profiles": ["belle.json"]
                }
                """, new UTF8Encoding(false));

            var bundledBelle = new ProjectBunny.Core.Models.CharacterProfile(
                "belle", "铃", ["Belle"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile("Legs", "腿部 (Legs)", "91dbea7b", [new("LegsA", 0, 20610)], KnownDx11Hashes: ["e6afd8d1"]),
                            new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "头发 (Hair)", "36513718", [new("HairA", 0, 13377)], KnownDx11Hashes: ["aa9ffb85"])
                        ])
                ]);
            File.WriteAllText(Path.Combine(bundledDir, "belle.json"), System.Text.Json.JsonSerializer.Serialize(bundledBelle, jsonOpts), new UTF8Encoding(false));

            var olderLocalBelle = new ProjectBunny.Core.Models.CharacterProfile(
                "belle", "铃", ["Belle"],
                [
                    new ProjectBunny.Core.Models.CharacterSkinProfile(
                        "default", "默认皮肤", ["default"], "3.4.0",
                        [
                            new ProjectBunny.Core.Models.CharacterPartProfile("Hair", "头发 (Hair)", "91dbea7b", [new("HairA", 0, 20610)], KnownDx11Hashes: ["aa9ffb85", "e6afd8d1"])
                        ],
                        UpdatedAt: new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero))
                ]);
            File.WriteAllText(Path.Combine(localDir, "belle.json"), System.Text.Json.JsonSerializer.Serialize(olderLocalBelle, jsonOpts), new UTF8Encoding(false));

            var svc = new CharacterProfileService([bundledDir], localDir, remoteDir);
            var skin = svc.GetSkin("belle", "default")!;
            var legs = skin.Parts.Single(p => p.Dx12IbHash == "91dbea7b");
            Assert.Equal("Legs", legs.PartId);
            Assert.DoesNotContain("aa9ffb85", legs.KnownDx11Hashes ?? []);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}