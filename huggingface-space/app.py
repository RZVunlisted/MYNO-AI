import asyncio
import os
import secrets
import subprocess
import time
from contextlib import asynccontextmanager

import httpx
import uvicorn
from fastapi import FastAPI, HTTPException, Request
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import JSONResponse, StreamingResponse

OLLAMA_URL = "http://127.0.0.1:11434"
MODEL_NAME = os.environ.get("MYNO_MODEL_NAME", "gemma3:4b").strip()
API_TOKEN = os.environ.get("MYNO_API_TOKEN", "").strip()
ollama_process: subprocess.Popen | None = None


@asynccontextmanager
async def lifespan(_: FastAPI):
    global ollama_process
    if not API_TOKEN:
        raise RuntimeError("Set MYNO_API_TOKEN as a private Space secret before starting this Space.")
    os.makedirs(os.environ.get("OLLAMA_MODELS", "/data/ollama"), exist_ok=True)
    ollama_process = subprocess.Popen(
        ["ollama", "serve"],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.STDOUT,
        env=os.environ.copy(),
    )
    async with httpx.AsyncClient(timeout=5) as client:
        for _ in range(90):
            if ollama_process.poll() is not None:
                raise RuntimeError("Ollama exited while starting")
            try:
                response = await client.get(f"{OLLAMA_URL}/api/tags")
                if response.is_success:
                    break
            except httpx.HTTPError:
                pass
            await asyncio.sleep(2)
        else:
            raise RuntimeError("Ollama did not start")

    # Pull on first start; Ollama reuses its local cache when it survives a restart.
    result = await asyncio.to_thread(
        subprocess.run,
        ["ollama", "pull", MODEL_NAME],
        check=False,
        capture_output=True,
        text=True,
        timeout=1800,
    )
    if result.returncode:
        raise RuntimeError("Could not load MYNO_MODEL_NAME: " + result.stderr[-1200:])
    yield
    if ollama_process and ollama_process.poll() is None:
        ollama_process.terminate()


app = FastAPI(title="MYNO AI Inference API", lifespan=lifespan)
app.add_middleware(
    CORSMiddleware,
    allow_origins=["http://127.0.0.1:43167", "http://localhost:43167"],
    allow_credentials=False,
    allow_methods=["GET", "POST", "OPTIONS"],
    allow_headers=["Authorization", "Content-Type"],
)


def authorize(request: Request) -> None:
    supplied = request.headers.get("authorization", "")
    if not secrets.compare_digest(supplied, "Bearer " + API_TOKEN):
        raise HTTPException(status_code=401, detail="Invalid MYNO access token")


@app.get("/health")
async def health():
    return {"ok": True}


@app.get("/api/tags")
async def tags(request: Request):
    authorize(request)
    async with httpx.AsyncClient(timeout=30) as client:
        response = await client.get(f"{OLLAMA_URL}/api/tags")
        return JSONResponse(response.json(), status_code=response.status_code)


@app.post("/api/chat")
async def chat(request: Request):
    authorize(request)
    payload = await request.json()
    client = httpx.AsyncClient(timeout=None)
    upstream = await client.send(
        client.build_request("POST", f"{OLLAMA_URL}/api/chat", json=payload),
        stream=True,
    )
    if upstream.status_code >= 400:
        body = await upstream.aread()
        await upstream.aclose()
        await client.aclose()
        return JSONResponse(
            {"error": body.decode("utf-8", errors="replace")},
            status_code=upstream.status_code,
        )

    async def stream():
        try:
            async for chunk in upstream.aiter_raw():
                yield chunk
        finally:
            await upstream.aclose()
            await client.aclose()

    return StreamingResponse(stream(), media_type="application/x-ndjson")


if __name__ == "__main__":
    uvicorn.run(app, host="0.0.0.0", port=7860, log_level="info")
