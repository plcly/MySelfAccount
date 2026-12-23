using AvaSlefAccount.Models;
using Microsoft.EntityFrameworkCore;

namespace AvaSlefAccount.Services;

public class AccountDbContext : DbContext
{
    public DbSet<Account> Accounts { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseSqlite($"Data Source={Settings.Instance.DbPath}");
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
