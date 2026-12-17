using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model
{
    /// <summary>M-6: only System and System.* are BCL namespaces; a domain namespace starting with "System" keeps its navigations.</summary>
    public class SystemNamespaceTests
    {
        [Fact]
        public void Navigation_to_a_type_in_a_namespace_starting_with_System_is_mapped()
        {
            using var db = new SystemsDomainModelFix.MfSystemsDb(Options());
            var order = db.Model.GetEntityType(typeof(SystemsDomainModelFix.MfSystemsOrder));

            Assert.NotNull(order.FindNavigation("Customer"));
            Assert.NotNull(db.Model.FindEntityType(typeof(SystemsDomainModelFix.MfSystemsCustomer)));
        }
    }
}

namespace SystemsDomainModelFix
{
    public class MfSystemsCustomer
    {
        public int Id { get; set; }
    }

    public class MfSystemsOrder
    {
        public int Id { get; set; }

        public int MfSystemsCustomerId { get; set; }

        public MfSystemsCustomer? Customer { get; set; }
    }

    public sealed class MfSystemsDb(Rarugitu.EfMicro.MicroContextOptions options) : Rarugitu.EfMicro.MicroContext(options)
    {
        public Rarugitu.EfMicro.MicroSet<MfSystemsOrder> Orders { get; set; } = null!;
    }
}
