# CI workflow

`ci.yml` builds Skywin and runs the headless tests on `windows-latest`. It lives here because the
GitHub token used so far lacks the `workflow` scope, so pushes that touch `.github/workflows` are
refused. To turn it on:

```powershell
gh auth refresh -h github.com -s workflow
mkdir .github/workflows
git mv packaging/github-actions/ci.yml .github/workflows/ci.yml
git commit -m "Enable CI workflow"
git push
```
