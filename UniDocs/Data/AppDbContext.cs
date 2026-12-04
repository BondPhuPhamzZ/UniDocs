using Microsoft.EntityFrameworkCore;
using UniDocs.Models;

namespace UniDocs.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<User> Users { get; set; }
        public DbSet<Course> Courses { get; set; }
        public DbSet<Document> Documents { get; set; }
        public DbSet<Report> Reports { get; set; }
        public DbSet<SavedDocument> SavedDocuments { get; set; }
        public DbSet<VnPayOrder> VnPayOrders => Set<VnPayOrder>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<VnPayOrder>(order =>
            {
                order.ToTable("VnPayOrders", "dbo", table => table.ExcludeFromMigrations());
                order.HasKey(o => o.Reference);
                order.Property(o => o.Reference).HasMaxLength(32).IsUnicode(false);
                order.Property(o => o.MerchantCode).HasMaxLength(8).IsUnicode(false);
                order.Property(o => o.GatewayTransactionNo).HasMaxLength(15).IsUnicode(false);
            });

            modelBuilder.Entity<Report>()
                .HasOne(r => r.Reporter)
                .WithMany()
                .HasForeignKey(r => r.ReporterId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SavedDocument>()
                .HasOne(s => s.User)
                .WithMany(u => u.SavedDocuments)
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Restrict);

        }

    }
}
