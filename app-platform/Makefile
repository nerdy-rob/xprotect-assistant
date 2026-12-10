# Builds XProtect Assistant for the App Platform.
#   make client   build the Smart Client microfrontend (needs Node 18+ and a Developer Portal npm login)
#   make image    build the container image (needs Docker)
#   make run      run the image locally on port 8080 (set MANAGEMENT_SERVER, and MODEL_URL for a model)
# Packaging, pushing and installing in the App Center use Milestone's App Builder (app-builder.sh or
# app-builder.ps1 from the Developer Portal); see README.md.

IMAGE ?= sandbox.io/xprotect-assistant:0.1.0
CLIENT := containers/xprotect-assistant/client

client:
	cd $(CLIENT) && npm install && npm run build:federation

image: client
	docker build -t $(IMAGE) containers/xprotect-assistant

run:
	docker run --rm -p 8080:8080 -e LEGACY_MANAGEMENT_SERVER=$(MANAGEMENT_SERVER) -e LEGACY_USE_TLS=$${USE_TLS:-true} -e MODEL_URL=$(MODEL_URL) $(IMAGE)

.PHONY: client image run
