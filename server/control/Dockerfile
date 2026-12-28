FROM python:3.12-slim AS build
WORKDIR /app
COPY requirements.txt .
RUN pip install --no-cache-dir --prefix=/install -r requirements.txt
RUN pip install --no-cache-dir polib==1.2.0
COPY . .
RUN python -c "import polib; polib.pofile('locale/ar/LC_MESSAGES/django.po', check_for_duplicates=True).save_as_mofile('locale/ar/LC_MESSAGES/django.mo')"

FROM python:3.12-slim
ENV PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1
COPY --from=build /install /usr/local
COPY --from=build /app /app
WORKDIR /app
# Only for collecting the files of the admin pages; the running container gets real values.
RUN NEXUS_SECRET_KEY=build-only-build-only-build-only-build-only NEXUS_DB_PASSWORD=build python manage.py collectstatic --noinput -v 0 && useradd --system --uid 10001 nexus
USER 10001
EXPOSE 8000
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 CMD ["python", "-c", "import urllib.request as u; u.urlopen('http://127.0.0.1:8000/health', timeout=4)"]
ENTRYPOINT ["sh", "entrypoint.sh"]
