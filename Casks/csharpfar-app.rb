cask "csharpfar-app" do
  arch arm: "arm64", intel: "x64"

  version "1.0.140"
  sha256 arm: "6e8087d26d15c799aecfa5ef635913887b6f5654c31cbe7164facfe4ce1a1b80",
         intel: "91fd8556874e9025e14a64902d2ffb51ec2a4880e02cee2e617056876f4062d0"

  url "https://github.com/DimonSmart/CSharpFar/releases/download/v#{version}/CSharpFar-v#{version}-osx-#{arch}-app.zip"
  name "CSharpFar"
  desc "Far-inspired terminal file manager built with C# and .NET"
  homepage "https://github.com/DimonSmart/CSharpFar"

  depends_on :macos

  app "CSharpFar.app"

  caveats <<~EOS
    CSharpFar.app opens its own native window with an embedded terminal.

    The macOS application is currently unsigned and not notarized. On first launch,
    macOS may require using Open from the Finder context menu.

    For a command-only installation use:
      brew install dimonsmart/csharpfar/csharpfar
  EOS
end
