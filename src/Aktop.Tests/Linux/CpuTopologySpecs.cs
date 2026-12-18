using Aktop.Readers;
using Aktop.Readers.Linux;
using Xunit;

namespace Aktop.Tests.Linux;

public sealed class CpuTopologySpecs
{
    [Theory]
    [InlineData("0,1,0,1", null, null, 2, null, null)]
    [InlineData("0,1,2,3", null, null, 4, null, null)]
    [InlineData("0,1,0,1,2,3", "0-3", "4,5", 4, 2, 2)]
    public void Sysfs_counts_packages_and_cores_and_maps_hybrid_logical_ids(
        string ids, string? performance, string? efficiency, int physical, int? performanceCores, int? efficiencyCores)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var cpuRoot = root.CreateSubdirectory("cpu");
            var coreIds = ids.Split(',');
            for (var i = 0; i < coreIds.Length; i++)
            {
                var topology = cpuRoot.CreateSubdirectory($"cpu{i}/topology");
                File.WriteAllText(Path.Combine(topology.FullName, "core_id"), coreIds[i]);
                File.WriteAllText(Path.Combine(topology.FullName, "physical_package_id"), i % 2 == 0 ? "0" : "1");
            }

            // CPU directories for offline threads are excluded.
            cpuRoot.CreateSubdirectory("cpu99");
            File.WriteAllText(Path.Combine(cpuRoot.FullName, "online"), $"0-{coreIds.Length - 1}\n");
            if (performance is not null)
                File.WriteAllText(Path.Combine(root.CreateSubdirectory("cpu_core").FullName, "cpus"), performance);
            if (efficiency is not null)
                File.WriteAllText(Path.Combine(root.CreateSubdirectory("cpu_atom").FullName, "cpus"), efficiency);

            Assert.Equal((new CpuShape(physical, performanceCores, efficiencyCores), (int?)coreIds.Length),
                LinuxCpuTopology.Read(cpuRoot.FullName, root.FullName, ""));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Falls_back_to_proc_cpuinfo_and_counts_the_same_core_id_once_per_package()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string info = """
                processor : 0
                physical id : 0
                core id : 3

                processor : 1
                core id : 3
                physical id : 0

                processor : 2
                physical id : 1
                core id : 3
                """;
            Assert.Equal(new CpuShape(2), LinuxCpuTopology.Read(root.FullName, root.FullName, info).Shape);
            Assert.Null(LinuxCpuTopology.Read(root.FullName, root.FullName, "processor : 0").Shape.Physical);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
