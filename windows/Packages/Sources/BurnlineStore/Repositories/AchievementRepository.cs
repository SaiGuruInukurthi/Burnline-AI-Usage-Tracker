//
//  AchievementRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>
/// The medals the shelves hold, and the two moments that follow one: it is
/// announced once and celebrated once. Awarding never overwrites: a medal
/// keeps the time its history first met it.
/// </summary>
public sealed class AchievementRepository(BurnlineDatabase database)
{
    /// <summary>Records every medal in the list it does not already hold.
    /// Returns how many were new.</summary>
    public int Award(IReadOnlyList<Achievement> achievements, long createdAt)
    {
        if (achievements.Count == 0)
            return 0;
        return database.Write((connection, transaction) =>
        {
            var added = 0;
            using var command = new SqliteCommand(
                """
                INSERT INTO achievements (key, tier, provider_id, value, awarded_at, created_at)
                VALUES ($key, $tier, $provider, $value, $awardedAt, $createdAt)
                ON CONFLICT (key, tier) DO NOTHING
                """,
                connection, transaction);
            var key = command.Parameters.Add("$key", SqliteType.Text);
            var tier = command.Parameters.Add("$tier", SqliteType.Text);
            var provider = command.Parameters.Add("$provider", SqliteType.Integer);
            var value = command.Parameters.Add("$value", SqliteType.Integer);
            var awardedAt = command.Parameters.Add("$awardedAt", SqliteType.Integer);
            var createdAtParameter = command.Parameters.Add("$createdAt", SqliteType.Integer);
            createdAtParameter.Value = createdAt;
            foreach (var achievement in achievements)
            {
                key.Value = achievement.Kind.Raw();
                tier.Value = achievement.Tier;
                provider.Value = achievement.Provider is string providerKey
                    ? database.ProviderId(providerKey)
                    : DBNull.Value;
                value.Value = achievement.Value;
                awardedAt.Value = achievement.AwardedAt;
                added += command.ExecuteNonQuery();
            }
            return added;
        });
    }

    /// <summary>
    /// The medals not yet announced, oldest first, and whether the store has
    /// ever announced one: a first import finds months of medals at once and
    /// announces none of them. Marks every returned medal announced in the
    /// same transaction, so a crash cannot announce one twice.
    /// </summary>
    public (IReadOnlyList<Achievement> Achievements, bool FirstEver) TakeUnannounced(long now)
    {
        return database.Write((connection, transaction) =>
        {
            bool firstEver;
            using (var count = new SqliteCommand(
                       "SELECT EXISTS (SELECT 1 FROM achievements WHERE announced_at IS NOT NULL)",
                       connection, transaction))
            {
                firstEver = Convert.ToInt64(count.ExecuteScalar()) == 0;
            }

            var found = Read(connection, transaction,
                "SELECT key, tier, provider_id, value, awarded_at FROM achievements " +
                "WHERE announced_at IS NULL ORDER BY awarded_at, id");
            if (found.Count == 0)
                return ((IReadOnlyList<Achievement>)found, firstEver);

            using var mark = new SqliteCommand(
                "UPDATE achievements SET announced_at = $now WHERE announced_at IS NULL",
                connection, transaction);
            mark.Parameters.AddWithValue("$now", now);
            mark.ExecuteNonQuery();
            return ((IReadOnlyList<Achievement>)found, firstEver);
        });
    }

    /// <summary>The medals earned but not yet shown, oldest first.</summary>
    public IReadOnlyList<Achievement> Uncelebrated() =>
        database.Read(connection =>
            Read(connection, null,
                "SELECT key, tier, provider_id, value, awarded_at FROM achievements " +
                "WHERE celebrated_at IS NULL ORDER BY awarded_at, id"));

    /// <summary>Marks the given medals celebrated; a medal already
    /// celebrated is left as it is.</summary>
    public void Celebrate(IReadOnlyList<Achievement> achievements, long now)
    {
        if (achievements.Count == 0)
            return;
        database.Write((connection, transaction) =>
        {
            using var command = new SqliteCommand(
                """
                UPDATE achievements SET celebrated_at = $now
                WHERE key = $key AND tier IS $tier AND celebrated_at IS NULL
                """,
                connection, transaction);
            var key = command.Parameters.Add("$key", SqliteType.Text);
            var tier = command.Parameters.Add("$tier", SqliteType.Text);
            var nowParameter = command.Parameters.Add("$now", SqliteType.Integer);
            nowParameter.Value = now;
            foreach (var achievement in achievements)
            {
                key.Value = achievement.Kind.Raw();
                tier.Value = achievement.Tier;
                command.ExecuteNonQuery();
            }
        });
    }

    /// <summary>Every medal earned, oldest first.</summary>
    public IReadOnlyList<Achievement> All() =>
        database.Read(connection =>
            Read(connection, null,
                "SELECT key, tier, provider_id, value, awarded_at FROM achievements ORDER BY awarded_at, id"));

    /// <summary>The medals first recorded since an instant.</summary>
    public IReadOnlyList<Achievement> Added(long sinceCreatedAt) =>
        database.Read(connection =>
        {
            using var command = new SqliteCommand(
                "SELECT key, tier, provider_id, value, awarded_at FROM achievements " +
                "WHERE created_at >= $since ORDER BY awarded_at, id", connection);
            command.Parameters.AddWithValue("$since", sinceCreatedAt);
            return Read(command);
        });

    private List<Achievement> Read(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = new SqliteCommand(sql, connection, transaction);
        return Read(command);
    }

    private List<Achievement> Read(SqliteCommand command)
    {
        var found = new List<Achievement>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            // A medal this build does not know (a newer catalogue's) is
            // skipped, never guessed.
            if (AchievementKindExtensions.FromRaw(rows.GetString(0)) is not AchievementKind kind)
                continue;
            string? provider = null;
            if (!rows.IsDBNull(2)
                && database.ProvidersById.TryGetValue(rows.GetInt64(2), out var providerKey))
                provider = providerKey;
            found.Add(new Achievement(
                kind,
                rows.IsDBNull(1) ? "" : rows.GetString(1),
                provider,
                rows.IsDBNull(3) ? 0 : rows.GetInt64(3),
                rows.GetInt64(4)));
        }
        return found;
    }
}
