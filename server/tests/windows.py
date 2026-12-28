"""
The panel and two gateways for the test "managed gateway" of tests/Nexus.SystemTests, reachable only from this PC.
Usage: python windows.py up <folder>   writes panel.json and ca.pem there
       python windows.py down
"""
import json
import os
import sys

import test_server as t

t.FILES += ["-f", os.path.join(t.HERE, "compose.windows.yml"), "-p", "nexus-windows-test"]
t.ENV["NEXUS_HOSTS"] = "panel.test,localhost"

if sys.argv[1] == "down":
    t.compose("down", "-v", "--remove-orphans")
else:
    t.ServerTests.setUpClass()
    t.compose("up", "-d", "gateway2", "edge")
    t.panel("Policy.objects.update(down_mbit=16,up_mbit=8)\nfor n,x in enumerate(('One','Two'),1): Gateway.objects.filter(name=x).update(endpoint=f'127.0.0.1:{51830+n}')")
    code, token = t.panel("""
from django.contrib.auth import get_user_model
u = get_user_model().objects.create_superuser('test', password=None)
print(f.new_code(Account.objects.get(), u)[1], f.new_app_token(u, 'Windows', u)[1])""").split()
    t.eventually(lambda: t.panel("print(sum(g.online for g in Gateway.objects.all()))") == "2", 20)
    with open(os.path.join(sys.argv[2], "ca.pem"), "w") as f:
        f.write(t.sh("pc", "cat /certs/ca.pem"))
    with open(os.path.join(sys.argv[2], "panel.json"), "w") as f:
        json.dump({"url": "https://localhost:18443", "code": code, "token": token, "gateway1": t.compose("ps", "-q", "gateway1").stdout.strip()}, f)
    print("ready")
