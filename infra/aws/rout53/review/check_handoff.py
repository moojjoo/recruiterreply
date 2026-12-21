"""Offline review of two private Terraform plan JSON files. Never print identifiers."""
import json
import sys

# Seven declarations, eight instances. Both validation records must stay managed.
OVERLAPS = {
    f"{kind}.prod_frontend[0]": f'module.frontend.{kind}.this["prod"]'
    for kind in (
        "aws_cloudfront_distribution", "aws_cloudfront_origin_access_control",
        "aws_s3_bucket", "aws_s3_bucket_policy", "aws_s3_bucket_ownership_controls",
        "aws_s3_bucket_public_access_block",
    )
}
for domain in ("recruiterreply.com", "www.recruiterreply.com"):
    address = f'aws_route53_record.prod_frontend_cert_validation["{domain}"]'
    OVERLAPS[address] = f"module.frontend.{address}"

RETAINED = {
    "aws_route53_zone.root", "aws_route53_record.api_dev", "aws_route53_record.api_prod",
    "aws_acm_certificate.prod_frontend[0]", "aws_acm_certificate_validation.prod_frontend[0]",
    "aws_cloudfront_function.prod_frontend_router[0]",
}


def require(condition):
    if not condition:
        raise ValueError("Rejected handoff")


def inspect(plan, expected):
    require(plan["complete"] is True and plan["errored"] is False)
    require(not any(plan.get(k) for k in ("deferred_changes", "resource_drift", "action_invocations")))
    require(all(c["status"] == "pass" for c in plan.get("checks", [])))
    require(all(c["actions"] == ["no-op"] for c in plan["output_changes"].values()))
    seen = {}
    addresses = set()
    for row in plan["resource_changes"]:
        addr = row["address"]
        change = row["change"]
        require(addr not in addresses and not row.get("previous_address") and not row.get("deposed"))
        addresses.add(addr)
        require(row["mode"] in ("managed", "data"))
        require(not change.get("importing") and not change.get("generated_config"))
        require(change["actions"] == (["forget"] if addr in expected else ["no-op"]))
        if row["mode"] == "managed":
            if addr in RETAINED or addr in OVERLAPS or addr in OVERLAPS.values():
                require(row["type"] == addr.split("[")[0].split(".")[-2])
                require(isinstance(change["before"]["id"], str) and change["before"]["id"])
            seen[addr] = change["before"]
    require(expected <= seen.keys())
    return seen


TEST_KEY = 'module.bff_sessions[0].aws_kms_key.sessions["test"]'
TEST_ALIAS = 'module.bff_sessions[0].aws_kms_alias.sessions["test"]'


def check(local, global_plan):
    losing = inspect(local, set(OVERLAPS))
    winning = inspect(global_plan, set())
    require({TEST_KEY, TEST_ALIAS} <= winning.keys())
    key, alias = winning[TEST_KEY], winning[TEST_ALIAS]
    require(isinstance(key["id"], str) and key["id"] and key["is_enabled"] is True)
    require(alias["name"] == "alias/recruiterreply-test-bff-sessions")
    require(alias["target_key_id"] == key["id"])
    require(set(OVERLAPS.values()) <= winning.keys())
    require(RETAINED | OVERLAPS.keys() == losing.keys())
    for source, target in OVERLAPS.items():
        identity = losing[source]["id"]
        require(isinstance(identity, str) and identity and winning[target]["id"] == identity)
        if source.startswith("aws_route53_record."):
            for field in ("zone_id", "name", "type", "records"):
                require(losing[source][field] == winning[target][field])


if __name__ == "__main__":
    try:
        if len(sys.argv) != 3:
            sys.exit("Usage: check_handoff.py LOCAL_PLAN_JSON GLOBAL_PLAN_JSON")
        with open(sys.argv[1]) as local_file, open(sys.argv[2]) as global_file:
            check(json.load(local_file), json.load(global_file))
    except (OSError, ValueError, TypeError, KeyError, AttributeError):
        sys.exit("HOLD: missing evidence, drift or unexpected actions. Review both plans privately.")
    print("Expected handoff actions and identities matched. Independent review and approval still required.")
