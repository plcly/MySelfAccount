using AvaSlefAccount.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AvaSlefAccount.Services;

public class AccountDbContext : DbContext
{
    public DbSet<Account> Accounts { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // SqliteConnectionStringBuilder escapes the path, so selections containing ';' or '='
        // are handled correctly.
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Settings.Instance.DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
        optionsBuilder.UseSqlite(connectionString);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.AccountCategory).IsRequired();
            entity.Property(e => e.AccountName).IsRequired();
            entity.Property(e => e.AccountKey).IsRequired();
            entity.Property(e => e.AccountValue).IsRequired();
        });
    }
}
