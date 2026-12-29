"""Run against the demo instance. Each successful run approves one day of leave."""
from datetime import date, timedelta
from pathlib import Path
from urllib.request import Request, urlopen
from urllib.error import HTTPError
import json
import os
import time


def api(port, path, token=None, data=None, expected=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    body = json.dumps(data).encode() if data is not None else None
    request = Request(f"http://127.0.0.1:{port}/api/{path}", body, headers)
    try:
        response = urlopen(request, timeout=10)
    except HTTPError as error:
        response = error
    with response:
        if response.status != expected:
            raise RuntimeError(f"{path}: expected {expected}, got {response.status}")
        return json.loads(response.read() or b"null")


def main():
    password = os.getenv("HR_DEMO_PASSWORD")
    if not password:
        lines = Path(__file__).with_name(".env").read_text(encoding="utf-8-sig").splitlines()
        password = next(line.split("=", 1)[1] for line in lines if line.startswith("HR_DEMO_PASSWORD="))

    def login(name):
        credentials = {"login": name, "password": password}
        return api(5301, "auth/login", data=credentials)["accessToken"]

    employee, manager, hr = map(login, ("employee", "manager", "hr"))
    api(5303, "leave/requests", expected=401)
    api(5302, "employees/", employee, expected=403)
    api(5302, "employees/", hr)
    api(5303, "leave/requests", employee, {}, 400)
    print("Authentication, roles and input validation OK")
    balance = api(5303, "leave/balance", employee)["remainingDays"]
    entries = api(5303, "leave/requests", employee)
    day = date.today() + timedelta(days=10)
    while any(item["start"] <= day.isoformat() <= item["end"] and item["status"] in ("Pending", "Approved")
              for item in entries):
        day += timedelta(days=1)
    for approved in [False, True]:
        dates = {"start": day.isoformat(), "end": day.isoformat()}
        entry = api(5303, "leave/requests", employee, dates, 201)
        path = "leave/requests/" + entry["id"]
        api(5303, path + "/cancel", manager, {}, 403)
        api(5303, "leave/requests", employee, dates, 409)
        decision = {"approved": approved}
        api(5303, path + "/decision", employee, decision, 403)
        api(5303, path + "/decision", manager, decision)
        api(5303, path + "/decision", manager, decision, 409)
        assert api(5303, "leave/balance", employee)["remainingDays"] == balance - int(approved)
        for _ in range(25):
            messages = api(5304, "notifications", employee)
            if any(item["requestId"] == entry["id"] for item in messages):
                break
            time.sleep(1)
        else:
            raise TimeoutError("No notification for " + entry["id"])
        assert sum(item["requestId"] == entry["id"] for item in messages) == 1
        assert all(item["requestId"] != entry["id"] for item in api(5304, "notifications", manager))
        print("Decision, balance and private notification OK:", "approved" if approved else "rejected")
        day += timedelta(days=1)
        while any(item["start"] <= day.isoformat() <= item["end"] for item in entries):
            day += timedelta(days=1)


if __name__ == "__main__":
    main()
