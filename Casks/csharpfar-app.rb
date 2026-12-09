cask "csharpfar-app" do
  arch arm: "arm64", intel: "x64"

  version "1.0.135"
  sha256 arm: "62da6ddad95bcf0d574688b79c81e2817015a9f0078e796e0f417d6f43460aba",
         intel: "053c7c448680fa2ac0dfd45043d534d264e824415bc99fb57b70392d9a1051e3"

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
