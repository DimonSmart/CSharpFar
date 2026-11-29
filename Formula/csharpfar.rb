class Csharpfar < Formula
  desc "Cross-platform, Far-inspired file manager built with C# and .NET"
  homepage "https://github.com/DimonSmart/CSharpFar"

  depends_on :macos

  on_macos do
    on_arm do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.134/CSharpFar-v1.0.134-osx-arm64.tar.gz"
      sha256 "af7046ae520d294e7ebb0a7832c7afd40f04a98269b8e6536c2746af3d3a0f55"
    end

    on_intel do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.134/CSharpFar-v1.0.134-osx-x64.tar.gz"
      sha256 "aa0cbb83d96f2fc267d859ada659d9db9ff78a4de873037c43b58d23c688c1b5"
    end
  end

  def install
    libexec.install "csharpfar"
    libexec.install "bundled-extensions" if File.directory?("bundled-extensions")
    bin.install_symlink libexec/"csharpfar"
  end

  test do
    assert_match version.to_s, shell_output("#{bin}/csharpfar --version")
  end
end
