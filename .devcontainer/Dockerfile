# Use the base image for .NET development
FROM mcr.microsoft.com/devcontainers/dotnet:11.0-resolute

# Install clang, xorriso, and lld
RUN apt-get update && apt-get install -y \
            clang \
            xorriso \
            lld \
            llvm \
            gdb \
            gdb-multiarch \
            qemu-system-x86 \
            qemu-system-arm \
            qemu-utils \
            && apt-get clean
