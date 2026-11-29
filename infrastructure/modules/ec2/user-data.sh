#!/bin/bash
# First-boot provisioning for the FilesIO API host (Amazon Linux 2023, arm64).
# Contains no secrets and no environment-specific values: configuration is read at deploy time
# from SSM Parameter Store and Secrets Manager (see deploy/ec2/deploy-api.sh).
# Check completion with: cloud-init status --wait
set -euxo pipefail

dnf -y upgrade --releasever=latest
dnf -y install docker nginx jq

systemctl enable --now docker

# Application directories. 1654 is the non-root "app" user of the .NET runtime images.
install -d -m 0755 /opt/files-io
install -d -m 0750 -o 1654 -g 1654 /opt/files-io/data
install -d -m 0755 /var/www/letsencrypt

# Nginx starts with the distribution default; deploy/ec2/setup-nginx-tls.sh installs the FilesIO
# site configuration and the Let's Encrypt certificate once DNS points to the Elastic IP.
systemctl enable --now nginx

# Automatic security updates for the host packages (does not touch containers).
dnf -y install dnf-automatic
sed -i 's/^apply_updates.*/apply_updates = yes/' /etc/dnf/automatic.conf
systemctl enable --now dnf-automatic.timer

# The SSM agent starts seconds after boot, often before a freshly created instance role has
# propagated in IAM; it then backs off for a long time ("unable to acquire credentials").
# Restarting it here, minutes later, registers the instance with Systems Manager right away.
systemctl restart amazon-ssm-agent
