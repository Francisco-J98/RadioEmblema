using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using RadioEmblema.Laboratorio;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Repite el corpus del fuzzing guiado por cobertura (entradas que llegan a ramas distintas y las que provocaron algún
/// fallo), con las mismas propiedades que comprueba el fuzzer. Se amplía con <c>tests/Laboratorio/fuzzing.sh</c>.
/// </summary>
public sealed class CorpusTests
{
    public static TheoryData<string> Names => new(FuzzTargets.Names);

    [Theory]
    [MemberData(nameof(Names))]
    public void Corpus_CumpleLasPropiedades(string target)
    {
        FuzzTarget run = FuzzTargets.Get(target);
        using ZipArchive zip = ZipFile.OpenRead(TestSupport.PathOf($"tests/Laboratorio/corpus/{target}.zip"));
        Assert.NotEmpty(zip.Entries);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using Stream stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            try
            {
                run(memory.ToArray());
            }
            catch (Exception ex)
            {
                Assert.Fail($"{target}/{entry.FullName}: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
