using MyASR.Models;

namespace MyASR.Tests.Models;

public class ModelCatalogTests
{
    [Test]
    public async Task All_IsNotEmpty_AndDefaultIsGigaAmE2eInt8()
    {
        await Assert.That(ModelCatalog.All).IsNotEmpty();
        await Assert.That(ModelCatalog.Default.Id).IsEqualTo("gigaam-v4-e2e-rnnt-int8");
    }

    [Test]
    public async Task Ids_AreUnique()
    {
        var ids = ModelCatalog.All.Select(m => m.Id).ToList();
        await Assert.That(ids.Distinct().Count()).IsEqualTo(ids.Count);
    }

    [Test]
    public async Task FolderNames_AreUnique()
    {
        var folders = ModelCatalog.All.Select(m => m.FolderName).ToList();
        await Assert.That(folders.Distinct().Count()).IsEqualTo(folders.Count);
    }

    [Test]
    public async Task EveryDescriptor_HasFiles_AndPositiveTotalBytes()
    {
        foreach (var m in ModelCatalog.All)
        {
            await Assert.That(m.Files).IsNotEmpty();
            await Assert.That(m.TotalBytes).IsGreaterThan(0L);
        }
    }

    [Test]
    public async Task EveryDescriptor_HasNonBlankDefaultBaseUri()
    {
        foreach (var m in ModelCatalog.All)
            await Assert.That(string.IsNullOrWhiteSpace(m.DefaultBaseUri)).IsFalse();
    }

    [Test]
    public async Task ById_UnknownOrNull_FallsBackToDefault()
    {
        await Assert.That(ModelCatalog.ById("no-such-model").Id).IsEqualTo(ModelCatalog.Default.Id);
        await Assert.That(ModelCatalog.ById(null).Id).IsEqualTo(ModelCatalog.Default.Id);
    }

    [Test]
    public async Task ById_KnownId_ReturnsThatModel()
    {
        await Assert.That(ModelCatalog.ById("gigaam-v3-rnnt").Kind).IsEqualTo(AsrEngineKind.RnnT);
        await Assert.That(ModelCatalog.ById("gigaam-v3-e2e-rnnt-int8").Kind).IsEqualTo(AsrEngineKind.RnnT);
        await Assert.That(ModelCatalog.ById("gigaam-v3-e2e-rnnt-fp32").Kind).IsEqualTo(AsrEngineKind.RnnT);
    }

    [Test]
    public async Task GigaAm_ListsTheFourExpectedFiles()
    {
        var names = ModelCatalog.GigaAmV3.Files.Select(f => f.LocalName).ToList();
        await Assert.That(names).Contains(GigaAmFiles.Encoder);
        await Assert.That(names).Contains(GigaAmFiles.Decoder);
        await Assert.That(names).Contains(GigaAmFiles.Joint);
        await Assert.That(names).Contains(GigaAmFiles.Vocab);
    }

    [Test]
    public async Task V4Models_AreListedWithBiasingAndTenSymbols()
    {
        foreach (var id in new[] { "gigaam-v4-e2e-rnnt-int8", "gigaam-v4-e2e-rnnt-fp32" })
        {
            var m = ModelCatalog.All.Single(x => x.Id == id);
            await Assert.That(m.MaxSymbolsPerStep).IsEqualTo(10);
            await Assert.That(m.SupportsTermBiasing).IsTrue();
        }
    }

    [Test]
    public async Task V4Models_EveryFileHasDigest()
    {
        foreach (var m in new[] { ModelCatalog.GigaAmV4E2eInt8, ModelCatalog.GigaAmV4E2eFp32 })
            foreach (var f in m.Files)
            {
                await Assert.That(f.Sha256).IsNotNull();
                await Assert.That(f.Sha256!.Length).IsEqualTo(64);
            }
    }

    [Test]
    public async Task V3Models_KeepFiveSymbolsAndNoBiasing()
    {
        foreach (var m in new[] { ModelCatalog.GigaAmV3, ModelCatalog.GigaAmV3Int8, ModelCatalog.GigaAmV3E2eInt8, ModelCatalog.GigaAmV3E2eFp32 })
        {
            await Assert.That(m.MaxSymbolsPerStep).IsEqualTo(5);
            await Assert.That(m.SupportsTermBiasing).IsFalse();
        }
    }

    [Test]
    public async Task GigaAmE2eInt8_MapsE2eInt8SourceFiles_ToStandardLocalNames()
    {
        var model = ModelCatalog.GigaAmV3E2eInt8;
        await Assert.That(model.Kind).IsEqualTo(AsrEngineKind.RnnT);
        var byLocal = model.Files.ToDictionary(f => f.LocalName, f => f.SourceRelativePath);
        await Assert.That(byLocal[GigaAmFiles.Encoder]).IsEqualTo("v3_e2e_rnnt_encoder.int8.onnx");
        await Assert.That(byLocal[GigaAmFiles.Decoder]).IsEqualTo("v3_e2e_rnnt_decoder.int8.onnx");
        await Assert.That(byLocal[GigaAmFiles.Joint]).IsEqualTo("v3_e2e_rnnt_joint.int8.onnx");
        await Assert.That(byLocal[GigaAmFiles.Vocab]).IsEqualTo("v3_e2e_rnnt_vocab.txt");
    }
}
