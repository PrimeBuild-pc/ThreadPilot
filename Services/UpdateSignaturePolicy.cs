/*
 * ThreadPilot - versioned policy for enforcing Authenticode on update releases.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Linq;
    using System.Reflection;

    public sealed class UpdateSignaturePolicy : IUpdateSignaturePolicy
    {
        private readonly SemanticVersion? requiredFromVersion;
        private readonly string? expectedPublisher;

        public UpdateSignaturePolicy()
            : this(
                GetAssemblyMetadata("UpdateSignatureRequiredFromVersion"),
                GetAssemblyMetadata("UpdateExpectedPublisher"))
        {
        }

        public UpdateSignaturePolicy(string? requiredFromVersion, string? expectedPublisher)
        {
            if (!string.IsNullOrWhiteSpace(requiredFromVersion))
            {
                if (!SemanticVersion.TryParse(requiredFromVersion, out var parsedVersion))
                {
                    throw new InvalidOperationException(
                        "The configured first signed update release is not a valid semantic version.");
                }

                this.requiredFromVersion = parsedVersion;
            }

            this.expectedPublisher = string.IsNullOrWhiteSpace(expectedPublisher)
                ? null
                : expectedPublisher.Trim();
        }

        public string? ExpectedPublisher => this.expectedPublisher;

        public bool IsSignatureRequired(SemanticVersion currentVersion, SemanticVersion releaseVersion)
        {
            return this.requiredFromVersion is not null &&
                   (currentVersion >= this.requiredFromVersion ||
                    releaseVersion >= this.requiredFromVersion);
        }

        public string GetExpectedPublisher()
        {
            return this.expectedPublisher
                ?? throw new InvalidOperationException(
                    "Authenticode is required for this release, but the expected production publisher is not configured.");
        }

        private static string? GetAssemblyMetadata(string name)
        {
            return typeof(UpdateSignaturePolicy).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => string.Equals(attribute.Key, name, StringComparison.Ordinal))
                ?.Value;
        }
    }
}
