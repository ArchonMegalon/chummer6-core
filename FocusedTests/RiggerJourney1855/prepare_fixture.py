"""Add review coverage to the exact existing normal-route fixture; never change its runner."""
import hashlib
import sys
from pathlib import Path

source, target = map(Path, sys.argv[1:])
data = source.read_bytes()
assert hashlib.sha256(data).hexdigest() == '67b97c9832193271b85a3e359a0c3c016afac6ebe0bf460d9409a7349231994e'
text = data.decode()
anchor = '                    AssertBoundFrame();\n                    // Fail a returning appearance'
assert text.count(anchor) == 1
text = text.replace(anchor, '                    AssertBoundFrame();\n'
    '                    await ReviewRiggerSelection1855(page, pageType, ui, autosoft);\n'
    '                    // Fail a returning appearance')
target.parent.mkdir(parents=True, exist_ok=True)
target.write_text(text)
