using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcidBoy.Server.Data.Migrations
{
    /// <summary>
    /// Seeds the Pokémon Gen 3 channel. Admins can add, reorder and delete channels, so this is SQL that looks at the
    /// rows there are instead of the scaffolded insert and update, which assume the seeded layout.
    /// </summary>
    public partial class AddPokemonGen3Channel : Migration
    {
        /// <summary>
        /// Adds the channel after Gen 2 and moves the later ones down a place, or adds it last when Gen 2 is gone.
        /// Changes nothing when a channel with that id exists.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    place integer;
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Channels" WHERE "Id" = 'pokemon-gen3') THEN
                        RETURN;
                    END IF;

                    SELECT "SortOrder" + 1 INTO place FROM "Channels" WHERE "Id" = 'pokemon-gen2';
                    IF place IS NULL THEN
                        SELECT COALESCE(MAX("SortOrder"), -1) + 1 INTO place FROM "Channels";
                    ELSE
                        UPDATE "Channels" SET "SortOrder" = "SortOrder" + 1 WHERE "SortOrder" >= place;
                    END IF;

                    INSERT INTO "Channels" ("Id", "Name", "Description", "SortOrder")
                    VALUES ('pokemon-gen3', 'Pokémon Gen 3', 'Emerald (English)', place);
                END $$;
                """);
        }

        /// <summary>
        /// Removes the channel only from the seeded layout: these five channels in this order, with Gen 3's name and
        /// description unchanged. Any other layout is an admin's, and stays as it is.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF (SELECT array_agg("Id" || ':' || "SortOrder" ORDER BY "SortOrder", "Id") FROM "Channels")
                            = ARRAY['general:0', 'pokemon-gen1:1', 'pokemon-gen2:2', 'pokemon-gen3:3', 'tetris:4']
                        AND EXISTS (SELECT 1 FROM "Channels" WHERE "Id" = 'pokemon-gen3'
                            AND "Name" = 'Pokémon Gen 3' AND "Description" = 'Emerald (English)') THEN
                        DELETE FROM "Channels" WHERE "Id" = 'pokemon-gen3';
                        UPDATE "Channels" SET "SortOrder" = 3 WHERE "Id" = 'tetris';
                    END IF;
                END $$;
                """);
        }
    }
}
