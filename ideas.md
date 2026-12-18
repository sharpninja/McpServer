# QBrain ideas

## Use CyberChef to turn diagnostic samples into regression fixtures

[CyberChef](https://github.com/gchq/CyberChef) could help inspect redacted MCP and JSONL samples offline. Use it to make line endings, whitespace, and unexpected prefixes visible, then turn a minimal reproduction into a fixture for the existing test suite.

**First candidate:** Reproduce the hook/monitor mismatch where one side expected a timestamp before XML and the other expected XML first. Use synthetic inputs in both orders and document which format the interface accepts or rejects.

**Scope:** An optional developer tool, not a QBrain dependency or a CI requirement. Use synthetic or redacted inputs and keep credentials and raw transcripts out of shared recipe links.
