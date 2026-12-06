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

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            RefreshSearchText();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken token = default)
        {
            RefreshSearchText();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, token);
        }

        private void RefreshSearchText()
        {
            foreach (var entry in ChangeTracker.Entries<Document>())
                if (entry.State is EntityState.Added or EntityState.Modified) entry.Entity.RefreshSearchText();
            foreach (var entry in ChangeTracker.Entries<Course>())
                if (entry.State is EntityState.Added or EntityState.Modified) entry.Entity.RefreshSearchText();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<VnPayOrder>(order =>
            {
                order.ToTable("VnPayOrders", "dbo");
                order.HasKey(o => o.Reference);
                order.Property(o => o.Reference).HasMaxLength(32).IsUnicode(false);
                order.Property(o => o.MerchantCode).HasMaxLength(8).IsUnicode(false);
                order.Property(o => o.GatewayTransactionNo).HasMaxLength(15).IsUnicode(false);
                order.HasIndex(o => new { o.MerchantCode, o.GatewayTransactionNo }, "IX_VnPayOrders_Merchant_Transaction")
                    .IsUnique().HasFilter("[GatewayTransactionNo] IS NOT NULL");
            });

            modelBuilder.Entity<User>().HasIndex(u => u.Email).IsUnique();
            modelBuilder.Entity<Course>().HasIndex(c => c.CourseCode).IsUnique();
            // The text is folded already, so a binary comparison is enough and far cheaper than a linguistic one.
            modelBuilder.Entity<Course>().Property(c => c.SearchText).HasMaxLength(400).UseCollation("Latin1_General_100_BIN2");
            modelBuilder.Entity<SavedDocument>().HasIndex(s => new { s.UserId, s.DocumentId }).IsUnique();

            modelBuilder.Entity<Document>(document =>
            {
                document.Property(d => d.SearchText).HasMaxLength(1000).UseCollation("Latin1_General_100_BIN2");
                document.HasIndex(d => new { d.Status, d.UploadDate, d.Id }).IsDescending(false, true, true);
                document.HasIndex(d => new { d.CourseId, d.Status, d.UploadDate, d.Id }).IsDescending(false, false, true, true);
                document.Property(d => d.ContentHash).IsUnicode(false);
                document.HasIndex(d => d.ContentHash, "IX_Documents_ContentHash")
                    .HasFilter("[ContentHash] IS NOT NULL");
                // The same file can be listed once. Deleted documents (Status 2) do not count.
                document.HasIndex(d => d.ContentHash, "UX_Documents_ContentHash_Listed").IsUnique()
                    .HasFilter("[ContentHash] IS NOT NULL AND [Status] <> 2");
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
