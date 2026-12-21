locals {
  ec2 = "arn:aws:ec2:${local.region}:${local.account}"
  create_tags = {
    StringEquals = {
      "aws:RequestTag/Application" = "recruiterreply"
      "aws:RequestTag/Environment" = "dev-isolated"
    }
  }
  pilot_tags = {
    StringEquals = {
      "ec2:ResourceTag/Application" = "recruiterreply"
      "ec2:ResourceTag/Environment" = "dev-isolated"
    }
  }

  provision = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid       = "FreezeAfterRescue"
        Effect    = "Allow"
        Action    = "s3:ListBucketVersions"
        Resource  = "arn:aws:s3:::recruiterreply-dev-rescue-${local.account}"
        Condition = { StringEquals = { "s3:prefix" = "pilot/incidents/" } }
      },
      {
        Sid    = "WriteRescue"
        Effect = "Allow"
        Action = "s3:PutObject"
        Resource = [
          "arn:aws:s3:::recruiterreply-dev-rescue-${local.account}/pilot/incidents/*",
          "arn:aws:s3:::recruiterreply-dev-rescue-${local.account}/pilot/probes/*"
        ]
        Condition = { StringEquals = {
          "s3:x-amz-server-side-encryption" = "AES256"
          "s3:if-none-match"                = "*"
        } }
      },
      {
        Sid      = "DiscoverDefaultWorkspace"
        Effect   = "Allow"
        Action   = "s3:ListBucket"
        Resource = local.bucket
        Condition = { StringEquals = {
          "s3:prefix" = ["recruiterreply/isolated-dev/workspaces/", local.key, "${local.key}.tflock"]
        } }
      },
      {
        Sid       = "CheckInitialPilotInventory"
        Effect    = "Allow"
        Action    = ["s3:ListBucket", "s3:ListBucketVersions"]
        Resource  = local.bucket
        Condition = { StringEquals = { "s3:prefix" = "recruiterreply/isolated-dev/" } }
      },
      {
        Sid      = "PilotState"
        Effect   = "Allow"
        Action   = ["s3:GetObject", "s3:PutObject"]
        Resource = [local.state, "${local.state}.tflock"]
      },
      {
        Sid      = "ReleasePilotLockOnly"
        Effect   = "Allow"
        Action   = "s3:DeleteObject"
        Resource = "${local.state}.tflock"
      },
      {
        Sid       = "BoundedHostOnly"
        Effect    = "Allow"
        Action    = "iam:CreateRole"
        Resource  = local.host
        Condition = { ArnEquals = { "iam:PermissionsBoundary" = local.ceiling } }
      },
      {
        Sid       = "HostInlinePolicy"
        Effect    = "Allow"
        Action    = "iam:PutRolePolicy"
        Resource  = local.host
        Condition = { ArnEquals = { "iam:PermissionsBoundary" = local.ceiling } }
      },
      {
        Sid      = "ReadHost"
        Effect   = "Allow"
        Action   = ["iam:GetRole", "iam:GetRolePolicy", "iam:ListRolePolicies", "iam:ListAttachedRolePolicies", "iam:TagRole"]
        Resource = local.host
      },
      {
        Sid      = "HostProfile"
        Effect   = "Allow"
        Action   = ["iam:GetInstanceProfile", "iam:CreateInstanceProfile", "iam:TagInstanceProfile", "iam:AddRoleToInstanceProfile"]
        Resource = local.profile
      },
      {
        Sid       = "PassPilotHostToEC2"
        Effect    = "Allow"
        Action    = "iam:PassRole"
        Resource  = local.host
        Condition = { StringEquals = { "iam:PassedToService" = "ec2.amazonaws.com" } }
      },
      {
        Sid      = "UnattachedLifecyclePolicy"
        Effect   = "Allow"
        Action   = ["iam:CreatePolicy", "iam:GetPolicy", "iam:GetPolicyVersion", "iam:TagPolicy"]
        Resource = "arn:aws:iam::${local.account}:policy/${local.prefix}-lifecycle"
      },
      {
        Sid    = "RegionalDiscovery"
        Effect = "Allow"
        Action = [
          "ec2:DescribeVpcs", "ec2:DescribeVpcAttribute", "ec2:DescribeSubnets",
          "ec2:DescribeSecurityGroups", "ec2:DescribeSecurityGroupRules", "ec2:DescribeImages",
          "ec2:DescribeInstances", "ec2:DescribeInstanceTypes", "ec2:DescribeInstanceAttribute",
          "ec2:DescribeInstanceCreditSpecifications", "ec2:DescribeVolumes",
          "ec2:DescribeVolumeAttribute", "ec2:DescribeNetworkInterfaces", "ec2:DescribeTags"
        ]
        Resource  = "*"
        Condition = { StringEquals = { "aws:RequestedRegion" = local.region } }
      },
      {
        Sid       = "TaggedVpc"
        Effect    = "Allow"
        Action    = "ec2:CreateVpc"
        Resource  = "${local.ec2}:vpc/*"
        Condition = local.create_tags
      },
      {
        Sid       = "NewSubnetAndGroup"
        Effect    = "Allow"
        Action    = ["ec2:CreateSubnet", "ec2:CreateSecurityGroup"]
        Resource  = ["${local.ec2}:subnet/*", "${local.ec2}:security-group/*"]
        Condition = local.create_tags
      },
      {
        Sid       = "PilotVpcOnly"
        Effect    = "Allow"
        Action    = ["ec2:ModifyVpcAttribute", "ec2:CreateSubnet", "ec2:CreateSecurityGroup"]
        Resource  = "${local.ec2}:vpc/*"
        Condition = local.pilot_tags
      },
      {
        Sid       = "RemoveDefaultEgress"
        Effect    = "Allow"
        Action    = "ec2:RevokeSecurityGroupEgress"
        Resource  = "${local.ec2}:security-group/*"
        Condition = local.pilot_tags
      },
      {
        Sid       = "TagOnlyDuringCreation"
        Effect    = "Allow"
        Action    = "ec2:CreateTags"
        Resource  = [for type in ["vpc", "subnet", "security-group", "instance", "volume"] : "${local.ec2}:${type}/*"]
        Condition = { StringEquals = { "ec2:CreateAction" = ["CreateVpc", "CreateSubnet", "CreateSecurityGroup", "RunInstances", "CreateVolume"] } }
      },
      {
        Sid      = "PilotInstance"
        Effect   = "Allow"
        Action   = "ec2:RunInstances"
        Resource = "${local.ec2}:instance/*"
        Condition = { StringEquals = merge(local.create_tags.StringEquals, {
          "ec2:InstanceType"       = "t3.small"
          "ec2:AvailabilityZone"   = "us-east-1a"
          "ec2:MetadataHttpTokens" = "required"
          "ec2:InstanceProfile"    = local.profile
        }) }
      },
      {
        Sid      = "ReviewedImage"
        Effect   = "Allow"
        Action   = "ec2:RunInstances"
        Resource = "arn:aws:ec2:${local.region}::image/ami-0a084a1652a5603a3"
      },
      {
        Sid       = "PilotNetworkOnly"
        Effect    = "Allow"
        Action    = "ec2:RunInstances"
        Resource  = ["${local.ec2}:subnet/*", "${local.ec2}:security-group/*"]
        Condition = local.pilot_tags
      },
      {
        Sid      = "PrivateInterface"
        Effect   = "Allow"
        Action   = "ec2:RunInstances"
        Resource = "${local.ec2}:network-interface/*"
        Condition = {
          # New interfaces have no supplied ID. Reject existing ENI IDs even
          # when an explicit private-address flag accompanies the request.
          Bool          = { "ec2:AssociatePublicIpAddress" = "false" }
          StringNotLike = { "ec2:NetworkInterfaceID" = "eni-*" }
        }
      },
      {
        Sid       = "EncryptedRoot"
        Effect    = "Allow"
        Action    = "ec2:RunInstances"
        Resource  = "${local.ec2}:volume/*"
        Condition = { Bool = { "ec2:Encrypted" = "true" }, StringEquals = { "ec2:VolumeType" = "gp3" }, NumericEquals = { "ec2:VolumeSize" = "10" } }
      },
      {
        Sid      = "EncryptedPilotDisk"
        Effect   = "Allow"
        Action   = "ec2:CreateVolume"
        Resource = "${local.ec2}:volume/*"
        Condition = {
          Bool          = { "ec2:Encrypted" = "true" }
          StringEquals  = merge(local.create_tags.StringEquals, { "ec2:VolumeType" = "gp3", "ec2:AvailabilityZone" = "us-east-1a" })
          NumericEquals = { "ec2:VolumeSize" = "20" }
        }
      },
      {
        Sid       = "AttachPilotDisk"
        Effect    = "Allow"
        Action    = "ec2:AttachVolume"
        Resource  = ["${local.ec2}:volume/*", "${local.ec2}:instance/*"]
        Condition = local.pilot_tags
      },
      {
        Sid      = "PilotSecretContainers"
        Effect   = "Allow"
        Action   = ["secretsmanager:CreateSecret", "secretsmanager:TagResource", "secretsmanager:DescribeSecret", "secretsmanager:GetResourcePolicy"]
        Resource = [for key in ["runtime", "edge-signing", "proxy", "bootstrap", "migration"] : "${local.secrets}/${key}-??????"]
      },
      {
        Sid      = "PilotLeaseTable"
        Effect   = "Allow"
        Action   = ["dynamodb:CreateTable", "dynamodb:DescribeTable", "dynamodb:DescribeTimeToLive", "dynamodb:DescribeContinuousBackups", "dynamodb:TagResource", "dynamodb:ListTagsOfResource"]
        Resource = local.table
      },
      {
        Sid       = "CreateBackupBucket"
        Effect    = "Allow"
        Action    = "s3:CreateBucket"
        Resource  = local.backups
        Condition = { StringEquals = { "aws:RequestedRegion" = local.region } }
      },
      {
        Sid    = "BackupBucketConfiguration"
        Effect = "Allow"
        Action = [
          "s3:ListBucket", "s3:GetBucketLocation", "s3:GetBucketTagging", "s3:PutBucketTagging",
          "s3:GetBucketPublicAccessBlock", "s3:PutBucketPublicAccessBlock", "s3:GetBucketVersioning",
          "s3:PutBucketVersioning", "s3:GetEncryptionConfiguration", "s3:PutEncryptionConfiguration",
          "s3:GetBucketPolicy", "s3:PutBucketPolicy", "s3:GetBucketAcl", "s3:GetBucketCORS",
          "s3:GetBucketLogging", "s3:GetBucketWebsite", "s3:GetLifecycleConfiguration",
          "s3:GetReplicationConfiguration", "s3:GetAccelerateConfiguration", "s3:GetBucketRequestPayment",
          "s3:GetBucketObjectLockConfiguration"
        ]
        Resource  = local.backups
        Condition = { StringEquals = { "s3:ResourceAccount" = local.account } }
      }
    ]
  })
}
