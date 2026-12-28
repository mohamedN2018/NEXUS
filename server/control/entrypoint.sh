#!/bin/sh
set -e
python manage.py migrate --noinput
python manage.py setup_roles
exec gunicorn panel.wsgi --bind 0.0.0.0:8000 --workers "${NEXUS_WORKERS:-2}" --threads 4 --timeout 30 --max-requests 2000 --max-requests-jitter 200 --worker-tmp-dir /dev/shm --access-logfile - --access-logformat '%(t)s %(m)s %(U)s %(s)s %(B)s %(M)sms'
