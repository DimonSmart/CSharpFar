class Csharpfar < Formula
  desc "Cross-platform, Far-inspired file manager built with C# and .NET"
  homepage "https://github.com/DimonSmart/CSharpFar"

  depends_on :macos

  on_macos do
    on_arm do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.140/CSharpFar-v1.0.140-osx-arm64.tar.gz"
      sha256 "d54317ae881f14fb1f5933d21cfe62e52f680e5c5f04914622e6c8aad3febd57"
    end

    on_intel do
      url "https://github.com/DimonSmart/CSharpFar/releases/download/v1.0.140/CSharpFar-v1.0.140-osx-x64.tar.gz"
      sha256 "66057302ed7dbc4d894cb49919d59a98d55f467c0077a15050812afd76717838"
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
