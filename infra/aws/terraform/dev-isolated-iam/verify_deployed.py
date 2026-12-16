"""Read-only AWS simulation for candidate or deployed RR-831 operators. No role assumption."""

import argparse

from verify import (ROOT, rendered, ACCOUNT, INSTANCE, KEY, PROVISION, RECOVER, REGION, ROLE, STATE,
                    aws, check, context_entries, verify_operators, verify_provisioning)


def matrix(provision=PROVISION, recover=RECOVER):
    total = verify_operators(provision, recover) + verify_provisioning(provision)

    failures = []

    def expect(actions, resources, context=None, denied=(), principal=provision):
        nonlocal total
        allowed = [(a, r) for a in actions for r in resources]
        try:
            total += check(principal, [*actions, *denied], resources, allowed, context)
        except ValueError as err:
            failures.append(str(err))

    bucket = STATE.split("/")[0]
    for prefix in ("recruiterreply/isolated-dev/workspaces/", "recruiterreply/isolated-dev/foundation.tfstate.tflock"):
        expect(["s3:ListBucket"], [bucket], {"s3:prefix": prefix})
    expect([], [KEY, KEY + ".tflock"], denied=["s3:DeleteObjectVersion", "s3:GetObjectVersion"])
    for role in (provision, recover):
        expect([], [PROVISION, RECOVER, ROLE], denied=["iam:DeleteRole", "iam:UpdateAssumeRolePolicy",
               "iam:DeleteRolePermissionsBoundary", "iam:AttachRolePolicy"], principal=role)
        expect([], ["*"], denied=["route53:ChangeResourceRecordSets", "ec2:CreateRoute",
               "ec2:CreateInternetGateway", "ec2:AssociateAddress", "ec2:CreateNatGateway",
               "ec2:AuthorizeSecurityGroupIngress", "iam:CreateAccessKey"], principal=role)

    regional = {"aws:RequestedRegion": REGION}
    ec2 = f"arn:aws:ec2:{REGION}:{ACCOUNT}:"
    tags = {"ec2:ResourceTag/Application": "recruiterreply", "ec2:ResourceTag/Environment": "dev-isolated"}
    new = {"aws:RequestTag/Application": "recruiterreply", "aws:RequestTag/Environment": "dev-isolated"}
    vpc = ec2 + "vpc/vpc-00000000000000000"
    sg = ec2 + "security-group/sg-00000000000000000"
    subnet = ec2 + "subnet/subnet-00000000000000000"
    volume = ec2 + "volume/vol-00000000000000000"
    instance = ec2 + "instance/" + INSTANCE
    describe = ["ec2:DescribeVpcs", "ec2:DescribeVpcAttribute", "ec2:DescribeSubnets",
                "ec2:DescribeSecurityGroups", "ec2:DescribeSecurityGroupRules", "ec2:DescribeImages",
                "ec2:DescribeInstances", "ec2:DescribeInstanceTypes", "ec2:DescribeInstanceAttribute",
                "ec2:DescribeInstanceCreditSpecifications", "ec2:DescribeVolumes",
                "ec2:DescribeVolumeAttribute", "ec2:DescribeNetworkInterfaces", "ec2:DescribeTags"]
    expect(describe, ["*"], regional)
    expect([], ["*"], {"aws:RequestedRegion": "us-west-2"}, denied=describe)
    expect(["ec2:CreateSubnet", "ec2:CreateSecurityGroup"], [vpc], tags)
    expect(["ec2:CreateSubnet"], [subnet], new)
    expect(["ec2:CreateSecurityGroup"], [sg], new)
    expect(["ec2:RevokeSecurityGroupEgress"], [sg], tags, ["ec2:AuthorizeSecurityGroupEgress"])
    expect(["ec2:RunInstances"], [subnet, sg], tags)
    expect(["ec2:RunInstances"], [f"arn:aws:ec2:{REGION}::image/ami-0a084a1652a5603a3"])
    new_interface = ec2 + "network-interface/*"
    private = {"ec2:AssociatePublicIpAddress": "false"}
    expect(["ec2:RunInstances"], [new_interface], private)
    for ctx in ({}, {"ec2:AssociatePublicIpAddress": "true"}):
        expect([], [new_interface], ctx, ["ec2:RunInstances"])
    expect([], [ec2 + "network-interface/eni-00000000000000000"], private, ["ec2:RunInstances"])
    expect([], [new_interface], private | {"ec2:NetworkInterfaceID": "eni-00000000000000000"},
           ["ec2:RunInstances"])
    expect([], [subnet, sg], tags | {"ec2:ResourceTag/Environment": "prod"}, ["ec2:RunInstances"])
    disk = {"ec2:Encrypted": "true", "ec2:VolumeType": "gp3", "ec2:VolumeSize": "10"}
    expect(["ec2:RunInstances"], [volume], disk)
    data = disk | new | {"ec2:VolumeSize": "20", "ec2:AvailabilityZone": "us-east-1a"}
    expect(["ec2:CreateVolume"], [volume], data)
    expect([], [volume], data | {"ec2:Encrypted": "false"}, ["ec2:CreateVolume"])
    expect(["ec2:AttachVolume"], [instance, volume], tags)
    expect([], [instance], tags, ["ec2:StopInstances", "ec2:TerminateInstances"], recover)
    for action, resource in (("CreateVpc", vpc), ("CreateSubnet", subnet), ("CreateSecurityGroup", sg),
                             ("RunInstances", instance), ("CreateVolume", volume)):
        expect(["ec2:CreateTags"], [resource], {"ec2:CreateAction": action})
        expect([], [resource], denied=["ec2:CreateTags"])

    profile = ROLE.replace(":role/", ":instance-profile/")
    expect(["iam:GetInstanceProfile", "iam:CreateInstanceProfile", "iam:TagInstanceProfile",
            "iam:AddRoleToInstanceProfile"], [profile])
    expect(["iam:GetRole", "iam:GetRolePolicy", "iam:ListRolePolicies", "iam:ListAttachedRolePolicies",
            "iam:TagRole"], [ROLE])
    expect(["iam:CreatePolicy", "iam:GetPolicy", "iam:GetPolicyVersion", "iam:TagPolicy"],
           [ROLE.replace(":role/", ":policy/").removesuffix("host") + "lifecycle"])
    secrets = [f"arn:aws:secretsmanager:{REGION}:{ACCOUNT}:secret:recruiterreply/dev-isolated/{name}-abcdef"
               for name in ("runtime", "edge-signing", "proxy", "bootstrap", "migration")]
    expect(["secretsmanager:CreateSecret", "secretsmanager:TagResource", "secretsmanager:DescribeSecret",
            "secretsmanager:GetResourcePolicy"], secrets, denied=["secretsmanager:GetSecretValue",
            "secretsmanager:PutSecretValue", "secretsmanager:DeleteSecret"])
    expect(["dynamodb:CreateTable", "dynamodb:DescribeTable", "dynamodb:DescribeTimeToLive",
            "dynamodb:DescribeContinuousBackups", "dynamodb:TagResource", "dynamodb:ListTagsOfResource"],
           [f"arn:aws:dynamodb:{REGION}:{ACCOUNT}:table/recruiterreply-dev-isolated-lifecycle"],
           denied=["dynamodb:DeleteTable", "dynamodb:PutItem"])
    backups = ["arn:aws:s3:::recruiterreply-dev-isolated-backups-example"]
    expect(["s3:CreateBucket"], backups, regional)
    expect(["s3:ListBucket", "s3:GetBucketLocation", "s3:GetBucketTagging", "s3:PutBucketTagging",
            "s3:GetBucketPublicAccessBlock", "s3:PutBucketPublicAccessBlock", "s3:GetBucketVersioning",
            "s3:PutBucketVersioning", "s3:GetEncryptionConfiguration", "s3:PutEncryptionConfiguration",
            "s3:GetBucketPolicy", "s3:PutBucketPolicy", "s3:GetBucketAcl", "s3:GetBucketCORS",
            "s3:GetBucketLogging", "s3:GetBucketWebsite", "s3:GetLifecycleConfiguration",
            "s3:GetReplicationConfiguration", "s3:GetAccelerateConfiguration", "s3:GetBucketRequestPayment",
            "s3:GetBucketObjectLockConfiguration"], backups, {"s3:ResourceAccount": ACCOUNT}, ["s3:DeleteBucket"])
    expect([], backups, {"s3:ResourceAccount": "000000000000"}, ["s3:PutBucketPolicy"])
    # Recheck the same launch as one six-resource IAM simulation. This
    # constructs no EC2 API request, and never assumes the provisioner.
    launch = [instance, volume, sg, subnet, new_interface,
              f"arn:aws:ec2:{REGION}::image/ami-0a084a1652a5603a3"]
    context = regional | new | tags | disk | {
        "ec2:InstanceProfile": profile, "ec2:MetadataHttpTokens": "required",
        "ec2:InstanceType": "t3.small", "ec2:AvailabilityZone": "us-east-1a",
        "ec2:AssociatePublicIpAddress": "false",
    }
    simulator = ("simulate-principal-policy", "--policy-source-arn") if provision == PROVISION else (
        "simulate-custom-policy", "--policy-input-list")
    evaluation, = aws("iam", *simulator, provision,
                      "--resource-handling-option", "EC2-VPC-EBS-Subnet", "--resource-arns", *launch,
                      "--action-names", "ec2:RunInstances",
                      "--context-entries", context_entries(context))["EvaluationResults"]
    decisions = {r["EvalResourceName"]: r["EvalResourceDecision"]
                 for r in evaluation["ResourceSpecificResults"]}
    if set(decisions) != set(launch) or evaluation["EvalDecision"] != "allowed" or any(
            v != "allowed" for v in decisions.values()):
        failures.append(f"Combined launch simulation: {decisions}")
    if failures:
        raise SystemExit(f"{total} matched decisions outside failed groups. HOLD:\n" + "\n".join(failures))
    return total


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidate", action="store_true", help="Test locally rendered policies instead of deployed roles")
    args = parser.parse_args()
    if aws("sts", "get-caller-identity")["Account"] != ACCOUNT:
        raise ValueError("Unexpected account")
    if args.candidate:
        ops = rendered(ROOT, "identities.tftest.hcl", "separate_operators")
        subjects = [ops[f'aws_iam_role_policy.operator["{mode}"]']["policy"] for mode in ("provision", "recover")]
        print(f"Candidate policies: {matrix(*subjects)} decisions and combined launch passed.")
    else:
        print(f"Deployed roles: {matrix()} decisions and combined launch passed.")
