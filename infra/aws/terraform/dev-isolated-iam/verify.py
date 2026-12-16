"""Review mocked Terraform policies through read-only AWS IAM APIs."""

import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parent
ACCOUNT = "178522450316"
REGION = "us-east-1"
ROLE = f"arn:aws:iam::{ACCOUNT}:role/recruiterreply-dev-isolated-host"
STATE = f"arn:aws:s3:::recruiterreply-terraform-state-{ACCOUNT}/recruiterreply"
KEY = STATE + "/isolated-dev/foundation.tfstate"
INSTANCE = "i-00000000000000000"
OTHER = "i-11111111111111111"
USER = "AROAEXAMPLEPILOT00000:"
PROVISION = ROLE.removesuffix("host") + "provision"
RECOVER = ROLE.removesuffix("host") + "recover"


def rendered(root, test, run):
    # Only mocked plan tests. No backend initialization or actual AWS IDs from state.
    result = subprocess.check_output(
        ["terraform", "test", "-filter=tests/" + test, "-json", "-verbose"], cwd=root
    )
    events = [json.loads(line) for line in result.splitlines()]
    plans = [e["test_plan"] for e in events if e["type"] == "test_plan" and e["@testrun"] == run]
    plan, = plans
    return {c["address"]: c["change"]["after"] for c in plan["resource_changes"]}


def aws(*args):
    return json.loads(subprocess.check_output(
        ["aws", "--region", REGION, "--output", "json", "--no-cli-pager", *args]
    ))


def context_entries(context):
    types = {"ec2:AssociatePublicIpAddress": "boolean", "ec2:Encrypted": "boolean",
             "ec2:VolumeSize": "numeric"}
    return json.dumps([
        {"ContextKeyName": k, "ContextKeyValues": v if isinstance(v, list) else [v],
         "ContextKeyType": "stringList" if isinstance(v, list) else types.get(k, "string")}
        for k, v in context.items()
    ])


def check(policy, actions, resources, allowed, context=None, boundary=None):
    if policy in (PROVISION, RECOVER):
        if boundary:
            raise ValueError("Never override deployed permissions boundaries")
        args = ["iam", "simulate-principal-policy", "--policy-source-arn", policy]
    else:
        args = ["iam", "simulate-custom-policy", "--policy-input-list", policy]
    args += ["--action-names", *actions, "--resource-arns", *resources]
    if boundary:
        args += ["--permissions-boundary-policy-input-list", boundary]
    if context:
        args += ["--context-entries", context_entries(context)]
    results = aws(*args)["EvaluationResults"]
    actual = set()
    seen = set()
    for result in results:
        for item in result.get("ResourceSpecificResults") or [result]:
            pair = (result["EvalActionName"], item["EvalResourceName"])
            seen.add(pair)
            if item.get("EvalResourceDecision", result["EvalDecision"]) == "allowed":
                actual.add(pair)
    if seen != {(a, r) for a in actions for r in resources} or actual != set(allowed):
        raise ValueError(f"Unexpected IAM results for {actions}: {actual ^ set(allowed)}")
    return len(seen)


def verify_runtime(host, boundary, lifecycle):
    secrets = f"arn:aws:secretsmanager:{REGION}:{ACCOUNT}:secret:recruiterreply/dev-isolated/"
    keys = [secrets + name + "-abcdef" for name in ("runtime", "edge-signing", "proxy", "bootstrap", "migration")]
    backup = "arn:aws:s3:::recruiterreply-dev-isolated-backups-example/postgres/test"
    image = f"arn:aws:ecr:{REGION}:{ACCOUNT}:repository/recruiterreply-backend"
    total = 0
    for session in (USER + INSTANCE, USER + OTHER, "AROADIFFERENTROLE0000:" + INSTANCE, None):
        ctx = {"aws:RequestedRegion": REGION, "s3:ResourceAccount": ACCOUNT}
        if session:
            ctx["aws:userid"] = session
        valid = session == USER + INSTANCE
        total += check(host, ["secretsmanager:GetSecretValue"], keys,
                       [("secretsmanager:GetSecretValue", k) for k in keys[:3]] if valid else [], ctx, boundary)
        total += check(host, ["s3:PutObject", "s3:GetObject", "s3:DeleteObject"], [backup, KEY],
                       [("s3:PutObject", backup)] if valid else [], ctx, boundary)
        total += check(host, ["ecr:BatchGetImage", "ecr:PutImage"], [image],
                       [("ecr:BatchGetImage", image)] if valid else [], ctx, boundary)
    table = f"arn:aws:dynamodb:{REGION}:{ACCOUNT}:table/example"
    lease = ["dynamodb:GetItem", "dynamodb:UpdateItem"]
    for values in ([INSTANCE], [OTHER], [INSTANCE, OTHER], None):
        total += check(lifecycle, lease + ["dynamodb:DeleteItem"], [table],
                       [(a, table) for a in lease] if values == [INSTANCE] else [],
                       {"dynamodb:LeadingKeys": values} if values else {})
    instance = f"arn:aws:ec2:{REGION}:{ACCOUNT}:instance/"
    power = ["ec2:StartInstances", "ec2:StopInstances"]
    total += check(lifecycle, power + ["ec2:TerminateInstances"], [instance + INSTANCE, instance + OTHER],
                   [(a, instance + INSTANCE) for a in power])
    return total


def verify_operators(provision, recover):
    lock = KEY + ".tflock"
    objects = [KEY, lock, STATE + "/dev/terraform.tfstate", STATE + "/prod/terraform.tfstate",
               STATE + "/isolated-dev-iam/bootstrap.tfstate"]
    actions = ["s3:GetObject", "s3:PutObject", "s3:DeleteObject", "s3:GetObjectVersion", "s3:DeleteObjectVersion"]
    total = check(provision, actions, objects,
                  [(a, r) for a in actions[:2] for r in (KEY, lock)] + [("s3:DeleteObject", lock)])
    total += check(recover, actions, objects, [("s3:GetObjectVersion", KEY)], {"s3:VersionId": "example"})
    total += check(recover, ["s3:GetObjectVersion"], [KEY], [])
    roles = [ROLE, ROLE.replace("-host", "-provision"), ROLE.replace("-host", "-recover")]
    for service in ("ec2.amazonaws.com", "lambda.amazonaws.com", None):
        total += check(provision, ["iam:PassRole", "iam:AttachRolePolicy", "iam:UpdateAssumeRolePolicy"], roles,
                       [("iam:PassRole", ROLE)] if service == "ec2.amazonaws.com" else [],
                       {"iam:PassedToService": service} if service else {})
    ceiling = ROLE.replace(":role/", ":policy/") + "-boundary"
    for value in (ceiling, ceiling + "-other", None):
        actions = ["iam:CreateRole", "iam:PutRolePolicy"]
        total += check(provision, actions, roles, [(a, ROLE) for a in actions] if value == ceiling else [],
                       {"iam:PermissionsBoundary": value} if value else {})
    bucket = STATE.split("/")[0]
    for prefix in ["recruiterreply/isolated-dev/foundation.tfstate", "recruiterreply/prod/", ""]:
        ctx = {"s3:prefix": prefix} if prefix else {}
        for role, action in [(provision, "s3:ListBucket"), (recover, "s3:ListBucketVersions")]:
            total += check(role, [action], [bucket], [(action, bucket)] if prefix.endswith(".tfstate") else [], ctx)
    for prefix in ("recruiterreply/isolated-dev/", "recruiterreply/", "recruiterreply/prod/"):
        inventory = ["s3:ListBucket", "s3:ListBucketVersions"]
        allowed = [(a, bucket) for a in inventory] if prefix == "recruiterreply/isolated-dev/" else []
        total += check(provision, inventory + ["s3:ListBucketMultipartUploads"], [bucket], allowed,
                       {"s3:prefix": prefix})
    return total


def verify_provisioning(provision):
    ec2 = f"arn:aws:ec2:{REGION}:{ACCOUNT}"
    tags = {"aws:RequestTag/Application": "recruiterreply", "aws:RequestTag/Environment": "dev-isolated"}
    vpc = ec2 + ":vpc/vpc-00000000000000000"
    instance = ec2 + ":instance/" + INSTANCE
    launch = tags | {"ec2:InstanceType": "t3.small", "ec2:AvailabilityZone": "us-east-1a",
                     "ec2:InstanceProfile": ROLE.replace(":role/", ":instance-profile/"),
                     "ec2:MetadataHttpTokens": "required"}
    total = check(provision, ["ec2:CreateVpc"], [vpc], [("ec2:CreateVpc", vpc)], tags)
    total += check(provision, ["ec2:CreateVpc", "ec2:DeleteVpc"], [vpc], [])
    for patch in [{}, {"ec2:InstanceType": "t3.medium"}, {"aws:RequestTag/Environment": "prod"},
                  {"ec2:MetadataHttpTokens": "optional"}, {"ec2:InstanceProfile": "unrelated"}]:
        total += check(provision, ["ec2:RunInstances", "ec2:StopInstances", "ec2:TerminateInstances"],
                       [instance], [] if patch else [("ec2:RunInstances", instance)], launch | patch)
    interface = ec2 + ":network-interface/eni-00000000000000000"
    for ctx in ({"ec2:AssociatePublicIpAddress": "true"}, {"ec2:NetworkInterfaceID": "eni-00000000000000000"}):
        total += check(provision, ["ec2:RunInstances"], [interface], [], ctx)
    for env in ["dev-isolated", "prod"]:
        ctx = {"ec2:ResourceTag/Environment": env, "ec2:ResourceTag/Application": "recruiterreply"}
        total += check(provision, ["ec2:ModifyVpcAttribute"], [vpc],
                       [("ec2:ModifyVpcAttribute", vpc)] if env == "dev-isolated" else [], ctx)
    total += check(provision, ["ec2:CreateRoute", "ec2:ReplaceRoute", "route53:ChangeResourceRecordSets",
                               "iam:CreatePolicyVersion", "iam:DeleteRolePermissionsBoundary",
                               "sts:AssumeRole", "secretsmanager:GetSecretValue"], ["*"], [])
    return total


def main():
    if aws("sts", "get-caller-identity")["Account"] != ACCOUNT:
        raise ValueError("Expected the reviewed AWS account")
    pilot = rendered(ROOT.parent / "envs/dev-isolated", "pilot.tftest.hcl", "pilot_is_disconnected")
    ops = rendered(ROOT, "identities.tftest.hcl", "separate_operators")
    for address, resource in (ops | pilot).items():
        if not address.startswith(("aws_iam_", "aws_s3_bucket_policy.")):
            continue
        for key in ("policy", "assume_role_policy"):
            if not resource.get(key):
                continue
            args = ["accessanalyzer", "validate-policy", "--policy-document", resource[key], "--policy-type"]
            if key == "assume_role_policy":
                args += ["RESOURCE_POLICY", "--validate-policy-resource-type", "AWS::IAM::AssumeRolePolicyDocument"]
            elif "bucket" in resource:
                args += ["RESOURCE_POLICY", "--validate-policy-resource-type", "AWS::S3::Bucket"]
            else:
                args += ["IDENTITY_POLICY"]
            for finding in aws(*args)["findings"]:
                print(finding["findingType"], finding["issueCode"])
                if finding["findingType"] != "SUGGESTION":
                    raise ValueError("Review the policy finding before proceeding")
    count = verify_runtime(pilot["aws_iam_role_policy.host[0]"]["policy"],
                           ops["aws_iam_policy.host_boundary[0]"]["policy"],
                           pilot["aws_iam_policy.lifecycle[0]"]["policy"])
    count += verify_operators(ops['aws_iam_role_policy.operator["provision"]']["policy"],
                              ops['aws_iam_role_policy.operator["recover"]']["policy"])
    count += verify_provisioning(ops['aws_iam_role_policy.operator["provision"]']["policy"])
    print(f"Passed {count} simulated action/resource decisions. No roles assumed or resources changed.")


if __name__ == "__main__":
    main()
