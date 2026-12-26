# NOMAD

NOMAD is a local-first virtual intelligence project. This repository contains its source code and project documentation. Runtime databases, local secrets, downloaded models, temporary experiments, and build output stay on the developer's machine.

## Start locally

- Windows: run `Start.bat` (or `Start-Dev.bat` for development).
- Linux/macOS: run `./start.sh` (or `./start-dev.sh` for development).

See `docs/` for project documentation and `AGENTS.md` for engineering guidance.

## Work with GitHub

GitHub stores a shared copy of the project and its history. After creating the GitHub repository named `NOMAD`, connect this local folder once:

```powershell
git remote add origin https://github.com/YOUR-USERNAME/NOMAD.git
git branch -M main
git push -u origin main
```

To download the latest changes before working:

```powershell
git pull
```

To upload your changes when you are ready:

```powershell
git add .
git commit -m "Describe your changes"
git push
```

Replace `YOUR-USERNAME` with your GitHub login. Git may open a browser to sign in the first time. Never add tokens, passwords, `config/nomad.local.json`, runtime data, downloaded models, or local build output to Git.
