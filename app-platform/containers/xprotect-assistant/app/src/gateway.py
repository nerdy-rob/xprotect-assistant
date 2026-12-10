"""Minimal client for the XProtect API Gateway REST configuration API (/api/rest/v1/...).

Every call uses the bearer token of the operator signed in to Smart Client, so XProtect applies that
operator's own permissions. The token is never stored.
"""
from __future__ import annotations

import os

import requests

VERIFY_TLS = os.getenv("VERIFY_TLS", "false").lower() == "true"  # self-signed certificates are common on-site
TIMEOUT = float(os.getenv("GATEWAY_TIMEOUT", "30"))


class GatewayError(Exception):
    def __init__(self, status: int, message: str):
        super().__init__(message)
        self.status = status


class Gateway:
    def __init__(self, server_url: str):
        self.base = server_url.rstrip("/") + "/api/rest/v1"

    def _get(self, session: requests.Session, path: str, token: str) -> dict:
        url = f"{self.base}/{path.lstrip('/')}"
        try:
            r = session.get(url, headers={"Authorization": f"Bearer {token}"}, timeout=TIMEOUT, verify=VERIFY_TLS)
        except requests.exceptions.RequestException as err:
            raise GatewayError(502, f"Could not reach the XProtect API Gateway: {err}") from None
        if r.status_code in (401, 403):
            raise GatewayError(r.status_code, "XProtect refused the request for this user (sign-in expired or no permission).")
        if not r.ok:
            raise GatewayError(r.status_code, f"API Gateway answered {r.status_code} for {path}")
        try:
            return r.json()
        except ValueError:
            raise GatewayError(502, f"API Gateway returned something other than JSON for {path}") from None

    @staticmethod
    def _items(body: dict) -> list[dict]:
        # Lists come back as {"array": [...]}; single items as {"data": {...}}
        if isinstance(body, dict):
            if isinstance(body.get("array"), list):
                return body["array"]
            if isinstance(body.get("data"), list):
                return body["data"]
        return []

    def list(self, session: requests.Session, resource: str, token: str) -> list[dict]:
        return self._items(self._get(session, resource, token))

    def children(self, session: requests.Session, resource: str, obj_id: str, child: str, token: str) -> list[dict]:
        return self._items(self._get(session, f"{resource}/{obj_id}/{child}", token))
