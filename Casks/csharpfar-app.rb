cask "csharpfar-app" do
  arch arm: "arm64", intel: "x64"

  version "1.0.136"
  sha256 arm: "830cfdc83aaad17c0b15cd1444ca409fc037663bb1d2e5849b3346af1529efa4",
         intel: "ced0f0b9515fb303d11857a47bbd8fcbc64a936f69b675b7ebab3a8750946af3"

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
