/*
 * ThreadPilot - publisher configuration for enforcing Authenticode on updates.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Linq;
    using System.Reflection;

    public sealed class UpdateSignaturePolicy : IUpdateSignaturePolicy
    {
        private readonly string? expectedPublisher;

        public UpdateSignaturePolicy()
            : this(GetAssemblyMetadata("UpdateExpectedPublisher"))
        {
        }

        public UpdateSignaturePolicy(string? expectedPublisher)
        {
            this.expectedPublisher = string.IsNullOrWhiteSpace(expectedPublisher)
                ? null
                : expectedPublisher;
        }

        public string? ExpectedPublisher => this.expectedPublisher;

        private static string? GetAssemblyMetadata(string name)
        {
            return typeof(UpdateSignaturePolicy).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Where(attribute => string.Equals(attribute.Key, name, StringComparison.Ordinal))
                .Select(attribute => attribute.Value)
                .FirstOrDefault();
        }
    }
}
