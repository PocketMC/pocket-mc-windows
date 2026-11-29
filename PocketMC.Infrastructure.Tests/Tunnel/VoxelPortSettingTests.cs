using System;
using System.IO;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Configuration;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public class VoxelPortSettingTests
{
    [Fact]
    public void TheProviderForNewServers_SurvivesSavingAndLoading()
    {
        string folder = Directory.CreateTempSubdirectory("vp-settings-").FullName;
        try
        {
            string path = Path.Combine(folder, "settings.json");
            var manager = new SettingsManager(path);
            AppSettings settings = manager.Load();
            Assert.Equal(TunnelProviders.Playit, settings.NewServerTunnelProvider);

            settings.NewServerTunnelProvider = TunnelProviders.VoxelPort;
            manager.Save(settings);
            manager.Save(manager.Load());

            Assert.Equal(TunnelProviders.VoxelPort, new SettingsManager(path).Load().NewServerTunnelProvider);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
