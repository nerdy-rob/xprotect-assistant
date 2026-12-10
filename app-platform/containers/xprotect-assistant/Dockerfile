FROM python:3.12-slim

WORKDIR /xpa/app
COPY app/requirements.txt ./requirements.txt
RUN pip install --no-cache-dir -r requirements.txt

# Backend-for-frontend
COPY app/src ./src
# The built microfrontend (npm run build:federation in client/, done by `make build`)
COPY client/dist ./client

ENV CLIENT_DIR=/xpa/app/client PORT=8080
EXPOSE 8080
HEALTHCHECK CMD python -c "import urllib.request; urllib.request.urlopen('http://localhost:8080/api/server-info')"

WORKDIR /xpa/app/src
ENTRYPOINT ["python", "main.py"]
