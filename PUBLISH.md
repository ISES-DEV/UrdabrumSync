# Publish Checklist

1. Update `UrdabrumSync/extension.yaml` version.
2. Run:
   `powershell -ExecutionPolicy Bypass -File .\publish-playnite-extension.ps1`
3. Validate generated files under `artifacts/release/`:
   - `UrdabrumSync-<version>.pext`
   - `UrdabrumSync-<version>.pext.sha256`
4. Install `.pext` in Playnite and run a manual sync smoke test.
5. Publish release artifact(s).
