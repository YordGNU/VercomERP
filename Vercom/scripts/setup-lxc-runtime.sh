#!/usr/bin/env bash
# ============================================================
# VERCOMERP - Runtime de Docker para LXC no privilegiado
#
# En un contenedor LXC (Proxmox) sin privilegios, runc no puede
# escribir el sysctl net.ipv4.ip_unprivileged_port_start al crear
# el netns del contenedor:
#   open sysctl net.ipv4.ip_unprivileged_port_start file:
#   reopen fd 8: permission denied
# y Docker no arranca ningun contenedor (falla tambien con
# --privileged y con --network none; solo funciona --network host).
#
# Solucion: usar crun (>= 1.15, soporta el spec OCI de Docker 29)
# como runtime por defecto. El compose no se toca.
#
#   Uso: sudo bash scripts/setup-lxc-runtime.sh [version]
# ============================================================
set -euo pipefail

VERSION="${1:-1.21}"
DEST=/usr/local/sbin/crun-$VERSION

if [ ! -x "$DEST" ]; then
    echo "> Descargando crun $VERSION"
    curl -fsSL -o "$DEST" \
        "https://github.com/containers/crun/releases/download/$VERSION/crun-$VERSION-linux-amd64"
    chmod +x "$DEST"
fi

echo "> $("$DEST" --version | head -1)"

mkdir -p /etc/docker
if [ -f /etc/docker/daemon.json ]; then
    cp /etc/docker/daemon.json "/etc/docker/daemon.json.bak.$(date +%s)"
fi
cat > /etc/docker/daemon.json <<EOF
{
  "default-runtime": "crun",
  "runtimes": {
    "crun": { "path": "$DEST" }
  }
}
EOF

systemctl reset-failed docker 2>/dev/null || true
systemctl restart docker
sleep 6

echo "> runtime por defecto: $(docker info --format '{{.DefaultRuntime}}')"
docker run --rm hello-world >/dev/null && echo "> OK los contenedores arrancan"
