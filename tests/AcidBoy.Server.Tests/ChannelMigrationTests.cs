using AcidBoy.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AcidBoy.Server.Tests;

/// <summary>Upgrades of servers whose admins may have changed the channels, each on its own database.</summary>
[Collection(ServerCollection.Name)]
public class ChannelMigrationTests(ServerFixture server)
{
    private const string Before = "PasswordAccounts";
    private const string Migration = "AddPokemonGen3Channel";

    [DockerFact]
    public async Task The_Seeded_Channels_Get_Gen_3_After_Gen_2_And_Roll_Back()
    {
        await using var db = await DatabaseBeforeAsync();

        await MigrateAsync(db, Migration);
        Assert.Equal(["general:0", "pokemon-gen1:1", "pokemon-gen2:2", "pokemon-gen3:3", "tetris:4"], await LayoutAsync(db));
        var gen3 = await db.Channels.AsNoTracking().SingleAsync(c => c.Id == "pokemon-gen3");
        Assert.Equal("Pokémon Gen 3", gen3.Name);
        Assert.Equal("Emerald (English)", gen3.Description);

        await MigrateAsync(db, Before);
        Assert.Equal(["general:0", "pokemon-gen1:1", "pokemon-gen2:2", "tetris:3"], await LayoutAsync(db));
    }

    [DockerFact]
    public async Task An_Admins_Order_Is_Kept_And_Not_Rolled_Back()
    {
        await using var db = await DatabaseBeforeAsync();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "Channels" SET "SortOrder" = CASE "Id"
                WHEN 'tetris' THEN 0 WHEN 'pokemon-gen2' THEN 1 WHEN 'general' THEN 3 ELSE 4 END;
            INSERT INTO "Channels" ("Id", "Name", "Description", "SortOrder") VALUES ('dr-mario', 'Dr. Mario', '', 2);
            """);

        string[] upgraded = ["tetris:0", "pokemon-gen2:1", "pokemon-gen3:2", "dr-mario:3", "general:4", "pokemon-gen1:5"];
        await MigrateAsync(db, Migration);
        Assert.Equal(upgraded, await LayoutAsync(db));

        await MigrateAsync(db, Before);
        Assert.Equal(upgraded, await LayoutAsync(db));
    }

    [DockerFact]
    public async Task A_Gen_3_Channel_An_Admin_Made_Is_Left_Alone()
    {
        await using var db = await DatabaseBeforeAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Channels" ("Id", "Name", "Description", "SortOrder") VALUES ('pokemon-gen3', 'Hoenn', 'Ours', 4);
            """);

        await MigrateAsync(db, Migration);
        Assert.Equal(["general:0", "pokemon-gen1:1", "pokemon-gen2:2", "tetris:3", "pokemon-gen3:4"], await LayoutAsync(db));
        var gen3 = await db.Channels.AsNoTracking().SingleAsync(c => c.Id == "pokemon-gen3");
        Assert.Equal("Hoenn", gen3.Name);
        Assert.Equal("Ours", gen3.Description);
    }

    [DockerFact]
    public async Task Without_Gen_2_The_Channel_Goes_Last()
    {
        await using var db = await DatabaseBeforeAsync();
        await db.Database.ExecuteSqlRawAsync("""DELETE FROM "Channels" WHERE "Id" = 'pokemon-gen2'""");

        await MigrateAsync(db, Migration);
        Assert.Equal(["general:0", "pokemon-gen1:1", "tetris:3", "pokemon-gen3:4"], await LayoutAsync(db));
    }

    /// <summary>A new database in the fixture's container, migrated up to just before the channel.</summary>
    private async Task<AcidBoyDb> DatabaseBeforeAsync()
    {
        string shared = server.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("AcidBoy")!;
        string name = $"channels_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(shared))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
            await create.ExecuteNonQueryAsync();
        }
        string own = new NpgsqlConnectionStringBuilder(shared) { Database = name, Pooling = false }.ConnectionString;
        var db = new AcidBoyDb(new DbContextOptionsBuilder<AcidBoyDb>().UseNpgsql(own).Options);
        await MigrateAsync(db, Before);
        return db;
    }

    private static Task MigrateAsync(AcidBoyDb db, string migration) => db.GetService<IMigrator>().MigrateAsync(migration);

    private static async Task<string[]> LayoutAsync(AcidBoyDb db) =>
        [.. (await db.Channels.AsNoTracking().OrderBy(c => c.SortOrder).ToListAsync()).Select(c => $"{c.Id}:{c.SortOrder}")];
}
